using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using Oracle.ManagedDataAccess.Client;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // Reads a table's rows and writes changes back as the connection's own user, as the other servers' editors do. Values travel as text in the form of the
    // query results (OracleCellValue); OracleEditValue says which text a column takes, OracleTableEdits makes the statements. Names come from
    // the catalog and are quoted where they need it; texts go in as parameters (Apply).
    internal sealed class OracleTableEditor : ITableEditor
    {
        // For a load, and for an apply as a whole. With the time a statement gets to end (OracleGuardedTransaction) it stays below the 60 seconds after which
        // the browser gives up (apiAgent.ts).
        internal const int TimeoutSeconds = 45;
        // For a row or the table that another session has locked. Short, because an answer helps more than a wait.
        internal const int LockSeconds = 5;

        // A table that was made or changed in the last second or so can't be read in a read-only transaction (tried: up to 1.2 seconds on XE).
        private const int JustChanged = 1466;
        private static readonly TimeSpan JustChangedPause = TimeSpan.FromMilliseconds(500);
        private const int JustChangedAttempts = 7;

        // "Resource busy": one number on some servers, the other on others.
        private const int Busy = 54;
        private const int BusyAfterWait = 30006;

        private readonly OracleConnection _connection;
        private readonly OracleSession _session;
        private readonly string _schema;
        private readonly OracleGuardedTransaction _transaction;

        internal OracleTableEditor(OracleConnection connection, OracleConnections connections, OracleSession session, string schema)
        {
            _connection = connection;
            _session = session;
            _schema = schema;
            _transaction = new OracleGuardedTransaction(connection, connections, session);
        }

        // Set when something on the connection didn't end: over when the connection may be closed. Null: now.
        internal Task? StillBusy => _transaction.StillBusy;

        // Shorter only in tests.
        internal int LimitSeconds { get; set; } = TimeoutSeconds;

        // ---- The catalog ----

        // The tables of the tree, and a materialized view's own, which has its name. Three round trips: the driver returns one result per statement.
        private const string TableQuery = @"
SELECT t.temporary AS ""Temporary"", t.external AS ""External"", t.read_only AS ""ReadOnly"",
       (SELECT COUNT(*) FROM sys.all_mviews m WHERE m.owner = t.owner AND m.container_name = t.table_name) AS ""MaterializedViews""
FROM sys.all_tables t
WHERE t.owner = :owner_name AND t.table_name = :object_name AND t.nested = 'NO' AND t.secondary = 'N' AND t.dropped = 'NO' AND (t.iot_type IS NULL OR t.iot_type = 'IOT')";

        // As OracleSchemaReader's, with what an edit must know.
        private const string ColumnsQuery = @"
SELECT c.column_name AS ""ColumnName"", c.data_type AS ""DataType"", c.data_type_owner AS ""TypeOwner"", c.data_precision AS ""Precision"",
       c.data_scale AS ""Scale"", c.data_length AS ""DataLength"", c.char_length AS ""CharLength"", c.char_used AS ""CharUsed"", c.nullable AS ""Nullable"",
       c.virtual_column AS ""IsVirtual"", c.default_length AS ""DefaultLength"", c.collation AS ""Collation"", i.generation_type AS ""IdentityType""
FROM sys.all_tab_cols c
LEFT JOIN sys.all_tab_identity_cols i ON i.owner = c.owner AND i.table_name = c.table_name AND i.column_name = c.column_name
WHERE c.owner = :owner_name AND c.table_name = :object_name AND c.user_generated = 'YES'
ORDER BY c.column_id NULLS LAST, c.internal_column_id";

        private const string KeyQuery = @"
SELECT k.column_name AS ""Name"", k.position AS ""Position"", c.status AS ""Status""
FROM sys.all_constraints c
JOIN sys.all_cons_columns k ON k.owner = c.owner AND k.constraint_name = c.constraint_name AND k.table_name = c.table_name
WHERE c.owner = :owner_name AND c.table_name = :object_name AND c.constraint_type = 'P'
ORDER BY k.position";

        private async Task<OracleEditTable> ReadTableAsync(string schema, string table, CancellationToken ct)
        {
            OracleIdentifier.WriteInput(schema, nameof(schema));
            OracleIdentifier.WriteInput(table, nameof(table));
            if (schema != _schema)
            {
                throw new ArgumentException("For Oracle the schema is the database: the two must be the same.", nameof(schema));
            }
            var names = new { owner_name = schema, object_name = table };
            var info = await _connection.QuerySingleOrDefaultAsync<OracleEditTableRow>(OracleCommands.Command(TableQuery, names, ct))
                ?? throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found.");
            var columns = (await _connection.QueryAsync<OracleColumnRow>(OracleCommands.Command(ColumnsQuery, names, ct))).ToList();
            var key = (await _connection.QueryAsync<OracleEditKeyRow>(OracleCommands.Command(KeyQuery, names, ct))).ToList();
            return new OracleEditTable(schema, table, info, columns, key, _session.Charset);
        }

        // ---- Rows ----

        public async Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default)
        {
            var clock = Stopwatch.StartNew();
            var info = await ReadTableAsync(schema, table, ct);

            filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
            if (filter is not null && OracleFilter.Problem(filter) is { } problem)
            {
                throw new InvalidScriptException(problem);
            }

            LoadedRows loaded;
            bool isUnclear;
            try
            {
                loaded = filter is null ? await LoadAsync(info, null, maxRows, maxValueChars, SecondsLeft(clock), ct) : await LoadFilteredAsync(info, filter, maxRows, maxValueChars, clock, ct);
                var keys = info.IsEditable ? await CheckKeysAsync(info, loaded, clock, ct) : KeyCheck.Clear;
                // Without a read-only transaction another session can have changed a key between the two queries.
                if (keys == KeyCheck.NotFound && filter is null)
                {
                    try
                    {
                        var again = await LoadAsync(info, null, maxRows, maxValueChars, SecondsLeft(clock), ct);
                        keys = await CheckKeysAsync(info, again, clock, ct);
                        loaded = again;
                    }
                    // No time for it: the rows that are here are shown, and not changed.
                    catch (TimeoutException)
                    {
                    }
                }
                isUnclear = keys != KeyCheck.Clear;
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException(LoadTookTooLong, ex);
            }
            finally
            {
                // A function in the filter can leave something behind in the session: a role that it set, a package's variables.
                await _transaction.EndAsync(discard: filter is not null);
            }

            var rows = loaded.Rows;
            var hasMore = rows.Count > maxRows;
            if (hasMore)
            {
                rows.RemoveAt(maxRows);
            }
            var readOnlyReason = info.ReadOnlyReason ?? (isUnclear ? UnclearKey : null);
            return new TableRows
            {
                Columns = info.Columns.Select(c => c.Column).ToList(),
                HasPrimaryKey = info.IsEditable && readOnlyReason is null,
                ReadOnlyReason = readOnlyReason,
                Rows = rows,
                HasMore = hasMore
            };
        }

        internal static readonly string LoadTookTooLong = string.Create(CultureInfo.InvariantCulture,
            $"Loading the rows took longer than {TimeoutSeconds} seconds and was stopped. A filter that the table's indexes can answer is faster.");

        internal const string Unreadable = "Oracle's driver can't read a value of the column \"{0}\": its offset is outside -12:59 to +14:00, or in UTC it is outside the years 1 to 9999. "
            + "A filter can leave such rows out.";

        internal const string UnclearKey = "These rows can't be changed here, because a change could go to another row: two of them show the same key, or a row's real key isn't the one that is shown "
            + "(data redaction, or a value that can't be read exactly). If only some rows have such a key, a filter can leave them out.";

        // RowIds: one for each row, when the table can be edited.
        private sealed record LoadedRows(List<TableRow> Rows, List<string> RowIds);

        // In a read-only transaction: a function in the filter can't change anything in it, except in a transaction of its own.
        private async Task<LoadedRows> LoadFilteredAsync(OracleEditTable info, string filter, int maxRows, int maxValueChars, Stopwatch clock, CancellationToken ct)
        {
            for (var attempt = 1; ; attempt++)
            {
                await _transaction.ChangeAsync("SET TRANSACTION READ ONLY", [], SecondsLeft(clock), ct);
                try
                {
                    return await LoadAsync(info, filter, maxRows, maxValueChars, SecondsLeft(clock), ct);
                }
                catch (OracleStatementException ex) when (ex.Number == JustChanged && attempt < JustChangedAttempts)
                {
                    await _transaction.EndAsync();
                    await Task.Delay(JustChangedPause, ct);
                }
            }
        }

        // One row more than asked, when there is one.
        private async Task<LoadedRows> LoadAsync(OracleEditTable info, string? filter, int maxRows, int maxValueChars, int secondsLeft, CancellationToken ct)
        {
            var command = _transaction.Command(SelectSql(info, filter, maxRows), []);
            // It has the user's filter in it, so it is hardly sent again.
            command.AddToStatementCache = filter is null;
            // All that is shown of a large value comes with its row, and one character more, which tells "longer" from "exactly". Without it
            // each large value costs round trips of its own (tried: 7 times as long).
            command.InitialLOBFetchSize = maxValueChars + 1;
            command.InitialLONGFetchSize = maxValueChars + 1;
            return await _transaction.QueryAsync(command, (running, reader) =>
            {
                var columns = OracleCellValue.ColumnsOf(reader)[..info.Columns.Count];
                var (rows, rowIds) = (new List<TableRow>(), new List<string>());
                // Rows that are here already don't hear of a Cancel.
                while (rows.Count <= maxRows && !running.IsStopping && reader.Read())
                {
                    rows.Add(ReadRow(reader, columns, maxValueChars));
                    if (info.IsEditable)
                    {
                        rowIds.Add(reader.GetString(columns.Length));
                    }
                }
                return new LoadedRows(rows, rowIds);
            }, secondsLeft, ct);
        }

        // Without FETCH FIRST, which Oracle turns into a subquery: the server sends rows only as they are asked for. The hint tells it that the first ones are wanted,
        // so that it follows the key's index instead of sorting the table.
        internal static string SelectSql(OracleEditTable info, string? filter, int maxRows)
        {
            var select = new StringBuilder();
            select.Append(CultureInfo.InvariantCulture, $"SELECT /*+ FIRST_ROWS({maxRows + 1}) */ ")
                .Append(string.Join(", ", info.Columns.Select(c => c.Kind == OracleEditKind.Json ? OracleEditValue.JsonText(c) : c.Written)))
                // For CheckKeysAsync.
                .Append(info.IsEditable ? ", ROWID" : "")
                .Append("\nFROM ").Append(info.WithSchema);
            if (filter is not null)
            {
                // On its own lines, so a -- comment at the end of the filter can't hide the closing bracket.
                select.Append("\nWHERE (\n").Append(filter).Append("\n)");
            }
            if (info.KeyColumns.Count > 0)
            {
                select.Append("\nORDER BY ").Append(string.Join(", ", info.KeyColumns.Select(c => c.Written)));
            }
            return select.ToString();
        }

        private static TableRow ReadRow(OracleDataReader reader, OracleCellValue.Column[] columns, int maxValueChars)
        {
            var values = new string?[columns.Length];
            List<int>? cut = null;
            for (var i = 0; i < values.Length; i++)
            {
                if (reader.IsDBNull(i))
                {
                    continue;
                }
                string text;
                try
                {
                    text = Text(reader, i, columns[i], maxValueChars);
                }
                // Something else than a refusal of the server: the driver can't make a value of what it got (OracleEditValue has the limits).
                catch (Exception ex) when (columns[i].Type == OracleDbType.TimeStampTZ && ex is InvalidTimeZoneException or ArgumentException or ArithmeticException)
                {
                    throw new InvalidScriptException(string.Format(CultureInfo.InvariantCulture, Unreadable, reader.GetName(i)), ex);
                }
                if (text.Length > maxValueChars)
                {
                    // Not between the two halves of a character outside the BMP.
                    text = text[..(char.IsHighSurrogate(text[maxValueChars - 1]) ? maxValueChars - 1 : maxValueChars)];
                    (cut ??= []).Add(i);
                }
                values[i] = text;
            }
            return new TableRow { Values = values, Cut = cut };
        }

        // The text the result grid shows for the value (OracleCellValue), except for a BINARY_FLOAT and BINARY_DOUBLE: the shortest text that is the same number, which
        // the grid's JSON number isn't always. Of a large value one character more than maxValueChars at most.
        private static string Text(OracleDataReader reader, int i, OracleCellValue.Column column, int maxValueChars)
        {
            switch (column.Type)
            {
                case OracleDbType.Clob or OracleDbType.NClob:
                    using (var clob = reader.GetOracleClob(i))
                    {
                        var start = new char[(int)Math.Min(clob.Length / 2, maxValueChars + 1)];
                        return new string(start, 0, Fill(start.Length, (at, count) => clob.Read(start, at, count)));
                    }
                case OracleDbType.Blob:
                    using (var blob = reader.GetOracleBlob(i))
                    {
                        // Two digits a byte.
                        var start = new byte[(int)Math.Min(blob.Length, maxValueChars / 2 + 1)];
                        return Convert.ToHexString(start, 0, Fill(start.Length, (at, count) => blob.Read(start, at, count)));
                    }
                default:
                    return OracleCellValue.Read(reader, i, column, long.MaxValue).Value switch
                    {
                        string text => text,
                        bool boolean => boolean ? "true" : "false",
                        float number => number.ToString("R", CultureInfo.InvariantCulture),
                        double number => number.ToString("R", CultureInfo.InvariantCulture),
                        var value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
                    };
            }
        }

        private static int Fill(int length, Func<int, int, int> read)
        {
            var at = 0;
            while (at < length && read(at, length - at) is > 0 and var got)
            {
                at += got;
            }
            return at;
        }

        // So many rows in one statement of the check below.
        private const int KeysAtOnce = 200;

        private enum KeyCheck
        {
            Clear,
            // Two rows show one key, or a key can't be checked. Another load would say the same: one SELECT sees one state of the table.
            Unclear,
            // A row's key isn't the one that was shown, which another session's change between the two queries does too.
            NotFound
        }

        // Whether a change of one of these rows could go to another one. Two rows with one key: it was switched on without a look at the rows that were there
        // (ENABLE NOVALIDATE), or data redaction shows 0 everywhere. Redaction can also show a made-up key for each row, which only the server can tell.
        private async Task<KeyCheck> CheckKeysAsync(OracleEditTable info, LoadedRows loaded, Stopwatch clock, CancellationToken ct)
        {
            var columns = info.Columns.ToList();
            var places = info.KeyColumns.Select(column => columns.IndexOf(column)).ToList();
            var keys = loaded.Rows.Select(row => places.Select(i => row.Values[i]).ToList()).ToList();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (keys.Any(key => key.Contains(null) || !seen.Add(string.Concat(key.Select(value => $"{value!.Length}:{value}")))))
            {
                return KeyCheck.Unclear;
            }
            foreach (var some in keys.Select((key, r) => (loaded.RowIds[r], (IReadOnlyList<string>)key!)).Chunk(KeysAtOnce))
            {
                try
                {
                    var check = OracleTableEdits.WrongKeys(info, some);
                    if (await _transaction.QueryAsync(_transaction.Command(check.Sql, check.Parameters), (_, reader) => reader.Read() ? reader.GetInt32(0) : 0, SecondsLeft(clock), ct) > 0)
                    {
                        return KeyCheck.NotFound;
                    }
                }
                // A shown key that is no value of its column, such as a date in year 0 from an old import. The rows can still be looked at.
                catch (Exception ex) when (ex is OracleStatementException or InvalidScriptException)
                {
                    return KeyCheck.Unclear;
                }
            }
            return KeyCheck.Clear;
        }

        // ---- Script ----

        public async Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            var (info, checkedChanges) = await CheckAsync(schema, table, changes, ct);
            return OracleTableEdits.Script(info, checkedChanges);
        }

        private async Task<(OracleEditTable Info, IReadOnlyList<TableChange> Changes)> CheckAsync(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct)
        {
            var info = await ReadTableAsync(schema, table, ct);
            changes = OracleTableEdits.EmptyAsNull(changes);
            OracleTableEdits.Validate(info, changes);
            OracleTableEdits.RefuseLost(info, changes, await LostAsync(OracleTableEdits.DoubtfulCharacters(info, changes), ct));
            await CheckRegionsAsync(OracleTableEdits.InRegions(info, changes), ct);
            return (info, changes);
        }

        // Which of these characters the server's character set doesn't have: it makes another one of them, without an error. The server is asked, because only it
        // has the tables of all its sets. No round trip for a server with Unicode.
        private async Task<IReadOnlySet<Rune>> LostAsync(IReadOnlyList<Rune> characters, CancellationToken ct)
        {
            var lost = new HashSet<Rune>();
            // A text has room for 4,000 bytes, and a character with its line break takes 6 at most.
            foreach (var some in characters.Chunk(500))
            {
                await using var command = _transaction.Command("SELECT TO_NCHAR(TO_CHAR(:p)) FROM SYS.DUAL",
                    [new OracleParameter("p", OracleDbType.NVarchar2) { Value = string.Join('\n', some) }]);
                command.CommandTimeout = OracleCommands.TimeoutSeconds;
                var kept = ((string?)await command.ExecuteScalarAsync(ct) ?? "").Split('\n');
                lost.UnionWith(some.Where((rune, i) => i >= kept.Length || kept[i] != rune.ToString()));
            }
            return lost;
        }

        // Refuses a time that comes twice in its region, and one whose offset there the driver couldn't read again.
        private async Task CheckRegionsAsync(IReadOnlyList<(int Index, string Column, string Text)> moments, CancellationToken ct)
        {
            foreach (var same in moments.GroupBy(moment => moment.Text))
            {
                await using var command = _transaction.Command(OracleEditValue.RegionQuery, [new OracleParameter("p", OracleDbType.Varchar2) { Value = same.Key }]);
                command.CommandTimeout = OracleCommands.TimeoutSeconds;
                string? problem;
                try
                {
                    await using var reader = await command.ExecuteReaderAsync(ct);
                    await reader.ReadAsync(ct);
                    problem = OracleEditValue.RegionProblem(same.Key, reader.GetInt32(0), reader.GetInt32(1) == 1);
                }
                catch (OracleException ex) when (OracleEditValue.IsAboutTheMoment(ex.Number))
                {
                    // No such region, or a time that the clocks leave out: the change itself gets the same error, and with its own number.
                    continue;
                }
                if (problem is not null)
                {
                    throw TableChangeRules.NotAsTyped(same.First().Index, same.First().Column, problem);
                }
            }
        }

        // ---- Apply ----

        public async Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            var clock = Stopwatch.StartNew();
            (var info, changes) = await CheckAsync(schema, table, changes, ct);
            var statements = OracleTableEdits.Statements(info, changes, literals: false);

            // The locks' errors have a change too: without one the UI says that the commit failed.
            int? changeIndex = statements[0].ChangeIndex;
            var locking = false;
            try
            {
                locking = true;
                await _transaction.ChangeAsync(OracleTableEdits.TableLock(info, LockSeconds), [], SecondsLeft(clock), ct);
                foreach (var rowLock in OracleTableEdits.Locks(info, changes, LockSeconds))
                {
                    changeIndex = rowLock.ChangeIndex;
                    await LockAsync(rowLock, SecondsLeft(clock), ct);
                }
                locking = false;

                var affected = 0;
                foreach (var statement in statements)
                {
                    changeIndex = statement.ChangeIndex;
                    var rows = await _transaction.ChangeAsync(statement.Sql, statement.Parameters, SecondsLeft(clock), ct);
                    // Each is about one row. A trigger, or a foreign key that deletes, can have changed it since the lock.
                    affected += rows == 1 ? rows : throw new NotDoneException(RowChanged);
                }
                changeIndex = null;
                // The last moment to stop: until here nothing is saved.
                ct.ThrowIfCancellationRequested();
                await _transaction.CommitAsync();
                return affected;
            }
            // Whatever it is: the transaction must not stay open, and the user must learn what became of the changes.
            catch (Exception ex)
            {
                await _transaction.EndAsync();
                if (ex is not OracleGuardedTransaction.NotConfirmedException)
                {
                    ct.ThrowIfCancellationRequested();
                }
                throw Failure(changeIndex, ex, locking);
            }
        }

        private async Task LockAsync(OracleEditStatement rowLock, int secondsLeft, CancellationToken ct)
        {
            var (rows, hidden) = await _transaction.QueryAsync(_transaction.Command(rowLock.Sql, rowLock.Parameters), (_, reader) =>
            {
                var found = 0;
                string? column = null;
                while (reader.Read())
                {
                    found++;
                    column ??= rowLock.JsonColumns.Where((_, i) => reader.GetInt32(i + 1) == 0).FirstOrDefault();
                }
                return (found, column);
            }, secondsLeft, ct);
            if (rows != 1)
            {
                // More than one: a key that was switched on without a look at the rows that were there (ENABLE NOVALIDATE).
                throw new NotDoneException(rows == 0 ? RowChanged : SameKey);
            }
            if (hidden is not null)
            {
                throw new NotDoneException(string.Format(CultureInfo.InvariantCulture, TypedJson, hidden));
            }
        }

        // What is left of the 45 seconds, for one statement. Never 0, which would be no limit.
        private int SecondsLeft(Stopwatch clock)
        {
            var seconds = LimitSeconds - (int)clock.Elapsed.TotalSeconds;
            return seconds > 0 ? seconds : throw new TimeoutException();
        }

        internal const string RowChanged = OracleTableEdits.RowChanged + ". Nothing was saved; reload and try again.";
        internal const string SameKey = "More than one row has this key, so nothing was saved.";
        internal const string TypedJson = "The JSON in \"{0}\" has dates, binary data or floating-point numbers, which its text can't show. Saved from here they would become plain texts "
            + "and numbers, so nothing was saved. Change it with a script.";
        internal static readonly string Locked = string.Create(CultureInfo.InvariantCulture,
            $"Another session has locked the row or the table, and didn't let go within {LockSeconds} seconds. Nothing was saved; try again when it is done.");
        internal static readonly string TookTooLong = string.Create(CultureInfo.InvariantCulture,
            $"The changes took longer than {TimeoutSeconds} seconds and were stopped. Another session may be adding a row with the same key, or have locked what this change also needs.");

        // The UI adds what to do. No inner exception goes with this text or with those above: its text would be shown instead.
        internal const string NotConfirmed = "The server didn't confirm that it saved the changes: the connection was lost, or the answer took too long.";

        // The server did as it was told, and yet the change isn't made as asked. The message is for the user.
        internal sealed class NotDoneException(string message) : Exception(message);

        // What the user learns. isLocking: it failed before anything was changed.
        internal static TableChangeFailedException Failure(int? changeIndex, Exception ex, bool isLocking) => ex switch
        {
            OracleGuardedTransaction.NotConfirmedException => new(null, NotConfirmed, null, mayBeSaved: true),
            NotDoneException => new(changeIndex, ex.Message),
            TimeoutException => new(changeIndex, TookTooLong),
            OracleStatementException { Number: Busy or BusyAfterWait } when isLocking => new(changeIndex, Locked),
            _ => new(changeIndex, ex.Message, ex)
        };
    }
}

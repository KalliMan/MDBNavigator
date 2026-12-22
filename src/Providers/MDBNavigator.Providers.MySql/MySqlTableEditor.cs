using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using MySqlConnector;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // Reads a table's rows and writes changes back as the connection's own user, as PostgresTableEditor and SqlServerTableEditor
    // do. Values travel as text in the form of the query results (MySqlCellValue); MySqlEditValue says which text a column takes,
    // MySqlTableEdits makes the statements. Names come from the catalog and are quoted; free texts go in as parameters (Apply).
    // The connection is this request's own: what the editor sets in its session (time_zone, sql_mode) the pool's reset
    // (ConnectionReset) takes away before anyone else gets it, as for MySqlActivityReader.
    internal sealed class MySqlTableEditor : ITableEditor
    {
        // A filter, or a change that waits for a lock, can't hold a connection for ever. For a load, and for an apply as a whole.
        // Less than the 60 seconds after which the browser gives up (apiAgent.ts). The driver's timeout covers a whole command,
        // the reading of its rows included, and ends it with KILL QUERY; when the server doesn't answer that within the driver's
        // CancellationTimeout (2 seconds), it closes the connection.
        internal const int TimeoutSeconds = 45;
        // COMMIT and ROLLBACK: they don't wait for locks, so a longer wait means the server or the network is in trouble.
        private const int EndSeconds = 5;
        // ER_WARNING_NOT_COMPLETE_ROLLBACK: "Some non-transactional changed tables couldn't be rolled back".
        private const int NotCompleteRollback = 1196;

        private readonly MySqlConnection _connection;
        private readonly MySqlServerInfo _server;

        public MySqlTableEditor(MySqlConnection connection, MySqlServerInfo server)
        {
            _connection = connection;
            _server = server;
        }

        // ---- The catalog ----

        // One round trip. The name is compared as bytes, written as a hex literal: no collation can call two names equal, and no
        // parameter is needed (the driver escapes a parameter with backslashes also under NO_BACKSLASH_ESCAPES, where the server
        // would keep them). Only base tables: a view isn't edited here. The engine says whether a rollback
        // undoes a change: ENGINES.TRANSACTIONS. The key comes from STATISTICS: MariaDB lists the hidden row_end of a table with
        // history in KEY_COLUMN_USAGE but in no list of columns.
        private static string CatalogSql(string table)
        {
            var name = "X'" + Convert.ToHexString(Encoding.UTF8.GetBytes(table)) + "'";
            return $@"
SELECT @@SESSION.sql_mode AS SqlMode, @@SESSION.time_zone AS TimeZone, CAST(@@SESSION.max_allowed_packet AS SIGNED) AS MaxAllowedPacket, t.ENGINE AS Engine, e.TRANSACTIONS AS Transactions
FROM information_schema.TABLES t
LEFT JOIN information_schema.ENGINES e ON e.ENGINE = t.ENGINE
WHERE t.TABLE_SCHEMA = DATABASE() AND CAST(t.TABLE_NAME AS BINARY) = {name} AND t.TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED');
SELECT COLUMN_NAME AS Name, DATA_TYPE AS DataType, COLUMN_TYPE AS ColumnType, CHARACTER_SET_NAME AS CharacterSet,
       IS_NULLABLE = 'YES' AS IsNullable, COLUMN_DEFAULT AS ColumnDefault, EXTRA AS Extra,
       CAST(NUMERIC_SCALE AS SIGNED) AS NumericScale, CAST(DATETIME_PRECISION AS SIGNED) AS DateTimePrecision,
       CAST(CHARACTER_MAXIMUM_LENGTH AS SIGNED) AS MaxLength, CAST(CHARACTER_OCTET_LENGTH AS SIGNED) AS OctetLength
FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) = {name}
ORDER BY ORDINAL_POSITION;
SELECT COLUMN_NAME AS Name, CAST(SEQ_IN_INDEX AS SIGNED) AS Position
FROM information_schema.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) = {name} AND INDEX_NAME = 'PRIMARY'
ORDER BY SEQ_IN_INDEX;";
        }

        private async Task<MySqlEditTable> ReadTableAsync(string schema, string table, CancellationToken ct)
        {
            // The schema is the connection's database (MySqlScriptGenerator.InDatabase); ignoring case for the same reason.
            QuoteInput(schema, nameof(schema));
            QuoteInput(table, nameof(table));
            if (!string.Equals(schema, _connection.Database, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("For MySQL and MariaDB the schema is the database: the two must be the same.", nameof(schema));
            }
            using var multi = await _connection.QueryMultipleAsync(MySqlCommands.Command(CatalogSql(table), ct: ct));
            var info = await multi.ReadSingleOrDefaultAsync<MySqlEditTableRow>();
            var columns = (await multi.ReadAsync<MySqlEditColumnRow>()).ToList();
            var key = (await multi.ReadAsync<MySqlEditKeyRow>()).ToList();
            return info is null
                ? throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found.")
                : new MySqlEditTable(table, info, columns, key, _server.IsMariaDb);
        }

        // ---- Rows ----

        public async Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default)
        {
            var info = await ReadTableAsync(schema, table, ct);

            filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
            if (filter is not null && MySqlFilter.Problem(filter, MySqlScriptRules.From(info.SqlMode, _server.IsMariaDb)) is { } problem)
            {
                throw new InvalidScriptException(problem);
            }

            var rows = new List<TableRow>();
            var hasMore = false;
            var readOnlyReason = info.ReadOnlyReason;
            if (info.Columns.Count > 0)
            {
                // A read-only transaction: the server refuses a write by a function in the filter (error 1792), also to a table
                // that can't roll back. It is never committed. Timestamps in UTC, as they are shown and written here, so the whole
                // filter runs in UTC (NOW() and CURDATE() in it too).
                await ExecuteAsync($"SET SESSION time_zone = '{MySqlTableEdits.Utc}'; START TRANSACTION READ ONLY", TimeoutSeconds, ct);
                try
                {
                    await using var command = new MySqlCommand(SelectSql(info, filter, maxRows, maxValueChars), _connection) { CommandTimeout = TimeoutSeconds };
                    await using var reader = await command.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                    {
                        if (rows.Count == maxRows)
                        {
                            hasMore = true;
                            break;
                        }
                        var row = ReadRow(reader, info, maxValueChars);
                        rows.Add(row);
                        if (info.IsEditable && (reader.GetInt32(info.Columns.Count) == 1
                            || row.Cut?.Any(i => info.Columns[i].Column.KeyPosition is not null) == true))
                        {
                            readOnlyReason = UnclearKey;
                        }
                    }
                }
                catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.CommandTimeoutExpired && !ct.IsCancellationRequested)
                {
                    throw new InvalidScriptException(LoadTookTooLong, ex);
                }
                finally
                {
                    await UndoAsync();
                }
            }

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

        internal const string UnclearKey = "One of these rows has a key that can't be told from another one here: it has a character that its column's "
            + "character set can't show, or it is longer than a value this tab shows. So the rows can't be changed here. A filter that leaves that row out makes the others editable.";

        // maxRows + 1 and one character (or byte) more only tell "more than" from "exactly": they are read, then dropped. Both
        // numbers come from the application, never from the client. The last column says whether a row's key has a text that
        // doesn't come back the same from its way to the app (CONVERT to utf8mb4 and back): such a key can't be written back.
        internal static string SelectSql(MySqlEditTable info, string? filter, int maxRows, int maxValueChars)
        {
            var select = new StringBuilder();
            select.Append("SELECT ").Append(string.Join(", ", info.Columns.Select(c => Selected(c, maxValueChars))))
                .Append(", ").Append(IsKeyUnclear(info))
                .Append("\nFROM ").Append(info.Quoted);
            if (filter is not null)
            {
                // On its own lines, so a -- or # comment at the end of the filter can't hide the closing bracket.
                select.Append("\nWHERE (\n").Append(filter).Append("\n)");
            }
            if (info.IsEditable)
            {
                select.Append("\nORDER BY ").Append(string.Join(", ", info.KeyColumns.Select(c => c.Quoted)));
            }
            return select.Append(CultureInfo.InvariantCulture, $"\nLIMIT {maxRows + 1}").ToString();
        }

        private static string IsKeyUnclear(MySqlEditTable info)
        {
            var texts = info.IsEditable ? info.KeyColumns.Where(c => c.Kind is MySqlEditKind.Text or MySqlEditKind.Enum or MySqlEditKind.Set).ToList() : [];
            return texts.Count == 0 ? "0"
                : "CASE WHEN " + string.Join(" AND ", texts.Select(c =>
                    $"CAST({c.Quoted} AS BINARY) = CAST(CONVERT(CONVERT({c.Quoted} USING utf8mb4) USING {c.CharacterSet}) AS BINARY)")) + " THEN 0 ELSE 1 END";
        }

        // Long values are cut by the server: LEFT counts characters, and .NET then cuts at UTF-16 units (ReadRow). A float is read
        // as the double it is: the server sends a float column's value with 6 digits. A double(M,D) comes as its text: the driver reads
        // some of 17 or more digits (181676157964160400.00) as the number next to it, and two rows could then show the same key.
        private static string Selected(MySqlEditColumn column, int maxValueChars) => column.Kind switch
        {
            MySqlEditKind.Text or MySqlEditKind.Json => string.Create(CultureInfo.InvariantCulture, $"LEFT({column.Quoted}, {maxValueChars + 1})"),
            // Two hex digits a byte, after 0x.
            MySqlEditKind.Binary or MySqlEditKind.Spatial => string.Create(CultureInfo.InvariantCulture, $"LEFT(CAST({column.Quoted} AS BINARY), {maxValueChars / 2})"),
            MySqlEditKind.Float => $"CAST({column.Quoted} AS DOUBLE)",
            MySqlEditKind.Double when column.FixedDecimals is not null => $"CAST({column.Quoted} AS CHAR)",
            _ => column.Quoted
        };

        private static TableRow ReadRow(MySqlDataReader reader, MySqlEditTable info, int maxValueChars)
        {
            var values = new string?[info.Columns.Count];
            List<int>? cut = null;
            for (var i = 0; i < values.Length; i++)
            {
                if (reader.IsDBNull(i))
                {
                    continue;
                }
                var text = Text(reader, i, info.Columns[i].Kind);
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

        // The text the result grid shows for the value (MySqlCellValue), except for a float and a double: the shortest text
        // that is the same number, which the grid's JSON number isn't always.
        internal static string Text(MySqlDataReader reader, int ordinal, MySqlEditKind kind) => kind switch
        {
            MySqlEditKind.Float => ((float)reader.GetDouble(ordinal)).ToString("R", CultureInfo.InvariantCulture),
            MySqlEditKind.Double => (reader.GetValue(ordinal) is string text ? double.Parse(text, CultureInfo.InvariantCulture) : reader.GetDouble(ordinal)).ToString("R", CultureInfo.InvariantCulture),
            MySqlEditKind.Decimal => reader.GetMySqlDecimal(ordinal).ToString(),
            _ => MySqlCellValue.From(reader.GetValue(ordinal), kind == MySqlEditKind.Date ? MySqlDbType.Date : MySqlDbType.DateTime) switch
            {
                string s => s,
                var v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""
            }
        };

        // ---- Script ----

        public async Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            var info = await ReadTableAsync(schema, table, ct);
            MySqlTableEdits.Validate(info, changes);
            return MySqlTableEdits.Script(info, changes);
        }

        // ---- Apply ----

        public async Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            var clock = Stopwatch.StartNew();
            var info = await ReadTableAsync(schema, table, ct);
            MySqlTableEdits.Validate(info, changes);

            // Before the transaction: an error here leaves nothing to undo. The words are the server's own (MySqlTableEdits).
            await ExecuteAsync($"SET SESSION sql_mode = '{MySqlTableEdits.ApplySqlMode(info.SqlMode).Replace("'", "''")}'", TimeoutSeconds, ct);

            // The session keeps its own time zone, so that NOW() in a default, in ON UPDATE or in a trigger is the time it is
            // for every other client. Only a statement with a timestamp value runs in UTC, as the tab shows such values. The zone
            // is switched only where the next statement needs the other one.
            var utc = $"SET SESSION time_zone = '{MySqlTableEdits.Utc}'";
            var sessionZone = $"SET SESSION time_zone = '{info.TimeZone.Replace("'", "''")}'";

            int? changeIndex = null;
            var committing = false;
            try
            {
                await ExecuteAsync("START TRANSACTION", TimeoutSeconds, ct);
                var affected = 0;
                var inUtc = false;
                foreach (var statement in MySqlTableEdits.Statements(info, changes, literals: false))
                {
                    changeIndex = statement.ChangeIndex;
                    if (statement.InUtc != inUtc)
                    {
                        await ExecuteAsync(statement.InUtc ? utc : sessionZone, SecondsLeft(clock), ct);
                        inUtc = statement.InUtc;
                    }
                    affected += await RunAsync(statement, SecondsLeft(clock), ct);
                }
                changeIndex = null;
                // The zone isn't put back after the last statement, nor after an error: only the COMMIT or the ROLLBACK follows,
                // at which nothing of the user's runs (triggers run within their statement, and there are no deferred checks), and
                // the pool's reset takes the zone away.
                // The last moment to stop: until here nothing is saved.
                ct.ThrowIfCancellationRequested();
                committing = true;
                // Not with the request's token: once sent, a commit is not stopped half-way, and its answer is what the user must learn.
                await ExecuteAsync("COMMIT", EndSeconds, CancellationToken.None);
                return affected;
            }
            // Whatever it is: the transaction must not stay open, and the user must learn what became of the changes.
            catch (Exception ex)
            {
                var notAllUndone = await UndoAsync();
                ct.ThrowIfCancellationRequested();
                throw Failure(changeIndex, ex, committing, notAllUndone);
            }
        }

        // What is left of the 45 seconds for all changes together, for one command. Never 0, which would be no limit.
        private static int SecondsLeft(Stopwatch clock)
        {
            var seconds = TimeoutSeconds - (int)clock.Elapsed.TotalSeconds;
            return seconds > 0 ? seconds : throw new TimeoutException();
        }

        private async Task<int> RunAsync(MySqlEditStatement statement, int secondsLeft, CancellationToken ct)
        {
            await using var command = new MySqlCommand(statement.Sql, _connection) { CommandTimeout = secondsLeft };
            command.Parameters.AddRange(statement.Parameters.ToArray());
            var rows = await command.ExecuteNonQueryAsync(ct);
            // Every statement is about one row. None: the row was changed or deleted since it was loaded, or the table didn't take
            // the new one. Found rows, not changed ones (UseAffectedRows off): an update to the value it has counts.
            return rows == 1 ? rows
                : throw new NotDoneException(statement.Kind == TableChangeKind.Insert ? RowNotTaken : RowChanged);
        }

        internal const string RowChanged = MySqlTableEdits.RowChanged + ". Nothing was saved; reload and try again.";
        internal const string RowNotTaken = MySqlTableEdits.RowNotTaken + ", so nothing was saved.";

        // The server did as it was told, and yet the change isn't made as asked. The message is for the user.
        internal sealed class NotDoneException(string message) : Exception(message);

        // ROLLBACK, for a load and for an apply that failed. Returns whether the server warned that a table without transactions
        // (written by a trigger) kept its change. A rollback that fails leaves the connection in doubt: the pool must not hand it out again.
        private async Task<bool> UndoAsync()
        {
            if (_connection.State != ConnectionState.Open)
            {
                // Lost: the server rolls back what a lost session had open.
                return false;
            }
            var notAllUndone = false;
            void Listen(object sender, MySqlInfoMessageEventArgs e) => notAllUndone |= e.Errors.Any(error => (int)error.ErrorCode == NotCompleteRollback);
            _connection.InfoMessage += Listen;
            try
            {
                await ExecuteAsync("ROLLBACK", EndSeconds, CancellationToken.None);
            }
            catch (Exception)
            {
                try
                {
                    await MySqlConnection.ClearPoolAsync(_connection);
                }
                catch (Exception)
                {
                    // What went wrong first is what the user learns.
                }
            }
            finally
            {
                _connection.InfoMessage -= Listen;
            }
            return notAllUndone;
        }

        private async Task ExecuteAsync(string sql, int timeout, CancellationToken ct)
        {
            await using var command = new MySqlCommand(sql, _connection) { CommandTimeout = timeout };
            await command.ExecuteNonQueryAsync(ct);
        }

        // The server refused the statement and its session goes on: for a COMMIT, the transaction was rolled back. Not when the
        // session itself ended (shut down, killed) or the answer didn't come (the driver's own codes are below 1000): then a
        // COMMIT may have been done.
        internal static bool IsRefusal(Exception ex)
            => ex is MySqlException { Number: >= 1000 } server && !MySqlConnectionLostException.IsLost(server)
                && server.ErrorCode is not (MySqlErrorCode.ServerShutdown or MySqlErrorCode.QueryInterrupted) && server.Number != ConnectionKilled;

        // MariaDB's ER_CONNECTION_KILLED, which MySqlConnector has no name for.
        private const int ConnectionKilled = 1927;

        // What the user learns. committing: the COMMIT was sent. notAllUndone: the rollback's warning 1196.
        internal static TableChangeFailedException Failure(int? changeIndex, Exception ex, bool committing, bool notAllUndone)
        {
            // A commit without an answer may have saved everything: the user must look.
            if (committing && !IsRefusal(ex))
            {
                return new TableChangeFailedException(null, NotConfirmed, null, mayBeSaved: true);
            }
            var failure = ex switch
            {
                NotDoneException => new TableChangeFailedException(changeIndex, ex.Message),
                TimeoutException or MySqlException { ErrorCode: MySqlErrorCode.CommandTimeoutExpired }
                    => new TableChangeFailedException(changeIndex, string.Create(CultureInfo.InvariantCulture,
                        $"The changes took longer than {TimeoutSeconds} seconds and were stopped; another session may have locked the row.")),
                // A lost connection: before the commit the server rolls back what the session had open.
                // No inner exception: the describer doesn't know an IOException.
                _ when MySqlConnectionLostException.IsLost(ex) => new TableChangeFailedException(changeIndex, MySqlConnectionLostException.Text),
                _ => new TableChangeFailedException(changeIndex, ex.Message, ex)
            };
            return notAllUndone
                ? new TableChangeFailedException(failure.ChangeIndex, Describe(failure) + "\n" + NotAllUndone)
                : failure;
        }

        // As ApplyTableChangesCommandHandler makes the user's text: the describer's for an inner exception. Without RowChanged's
        // "Nothing was saved", which NotAllUndone says more exactly.
        private static string Describe(TableChangeFailedException failure)
            => failure.InnerException is { } inner ? new MySqlErrorDescriber().Describe(inner)
                : failure.Message == RowChanged ? MySqlTableEdits.RowChanged + "."
                : failure.Message;

        // The UI adds what to do. No inner exception goes with this text or with those above: its text would be shown instead.
        internal const string NotConfirmed = "The server didn't confirm that it saved the changes: the connection was lost, or the answer took too long.";

        internal const string NotAllUndone = "Nothing was saved in this table, but a trigger also wrote to a table that can't roll back, and what it wrote there stays.";
    }
}

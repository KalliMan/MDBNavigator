using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace MDBNavigator.Providers.Sqlite
{
    // Reads a table's rows and writes changes back, as MySqlTableEditor does. Values travel as text (SqliteEditValue); SqliteTableEdits makes the
    // statements. Each call is a piece of work with a place, a thread and a connection of its own (SqliteWork): the filter is a user's SQL.
    // Only Apply opens the file so that it can be changed.
    internal sealed class SqliteTableEditor : ITableEditor
    {
        // For one call as a whole, the wait for a place included. With SqliteWork's 10 seconds until it gives up still less than the 60 after which the
        // browser does (apiAgent.ts).
        internal static readonly TimeSpan UsualTimeout = TimeSpan.FromSeconds(45);

        private readonly SqliteFolder _folder;
        private readonly SqliteWorkPlaces _places;
        private readonly string? _database;

        // database: null for a client without one (the connect test), which edits nothing.
        public SqliteTableEditor(SqliteFolder folder, SqliteWorkPlaces places, string? database)
        {
            _folder = folder;
            _places = places;
            _database = database;
        }

        // Another value only in a test: the messages name the usual one.
        internal TimeSpan Timeout { get; init; } = UsualTimeout;

        // Runs the body on its own thread. TimeoutException when the time is up. ChangesKeptException when the body doesn't stop then.
        private async Task<T> RunAsync<T>(bool write, Func<SqliteWork, T> body, CancellationToken ct)
        {
            if (!_places.Options.AllowWrites)
            {
                throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.EditData);
            }
            ct.ThrowIfCancellationRequested();
            var database = _database ?? throw new InvalidOperationException("Editing a SQLite table needs a database.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(Timeout);
            T result = default!;
            try
            {
                var work = await SqliteWork.StartAsync(_places, _folder, database, write, work => result = body(work), null, deadline.Token);
                await Task.WhenAny(work.Done, Task.Delay(System.Threading.Timeout.Infinite, deadline.Token));
                await work.EndAsync();
                // Over: the result, also when it came in the last moment, or the error.
                await work.Done;
                return result;
            }
            catch (Exception ex) when (deadline.IsCancellationRequested && ex is OperationCanceledException or SqliteFileException { SqliteErrorCode: raw.SQLITE_INTERRUPT })
            {
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException(null, ex);
            }
        }

        // ---- Rows ----

        public async Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default)
        {
            filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
            try
            {
                return await RunAsync(write: false, work =>
                {
                    var info = SqliteEditTable.Read(work, schema, table);
                    return filter is not null && SqliteFilter.Problem(filter) is { } problem ? throw new InvalidScriptException(problem)
                        : Load(work, info, filter, maxRows, maxValueChars);
                }, ct);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException(LoadTookTooLong, ex);
            }
        }

        internal static readonly string LoadTookTooLong = string.Create(CultureInfo.InvariantCulture,
            $"Loading the rows took longer than {UsualTimeout.TotalSeconds:0} seconds and was stopped. A filter that the table's indexes can answer is faster.");

        internal const string UnclearKey = "One of these rows has a key that can't tell it from the others here: it has a NULL in it, or it is longer than a value this tab "
            + "shows. So the rows can't be changed here. A filter that leaves that row out makes the others editable.";

        internal const string NotWritable = "This server's system user may not write this file, so its rows can't be changed here. That is for the administrator to change.";

        private TableRows Load(SqliteWork work, SqliteEditTable info, string? filter, int maxRows, int maxValueChars)
        {
            var rows = new List<TableRow>();
            var kinds = new SqliteCellKinds[info.Columns.Count];
            var hasMore = false;
            var readOnlyReason = info.ReadOnlyReason ?? (info.IsEditable && !_folder.CanWrite(_database!) ? NotWritable : null);
            var sql = Encoding.UTF8.GetBytes(SelectSql(info, filter, maxRows));
            var limit = work.Options.MaxValueBytes;
            try
            {
                limit = SqliteValueLimit.Set(work, sql, "SELECT");
                using var prepared = work.Prepare(sql, 0, out var rest);
                if (rest.Length > 0)
                {
                    // SqliteFilter should have seen it.
                    throw new InvalidScriptException(SqliteFilter.BracketsMessage);
                }
                if (raw.sqlite3_bind_parameter_count(prepared) > 0)
                {
                    throw new InvalidScriptException(SqliteFilter.ParameterMessage);
                }
                int result;
                while ((result = raw.sqlite3_step(prepared)) == raw.SQLITE_ROW)
                {
                    if (rows.Count == maxRows)
                    {
                        hasMore = true;
                        break;
                    }
                    var row = ReadRow(prepared, info, maxValueChars, kinds);
                    rows.Add(row);
                    if (info.IsEditable && info.Columns.Select((column, i) => (column, i)).Any(c => c.column.KeyPosition is not null
                        && (row.Values[c.i] is null || row.Cut?.Contains(c.i) == true)))
                    {
                        readOnlyReason ??= UnclearKey;
                    }
                }
                work.Must(result);
            }
            catch (SqliteException) when (work.ReadWithoutLock is { HasChanged: true })
            {
                throw new SqliteFileChangedException();
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_TOOBIG)
            {
                throw SqliteValueLimit.TooBig(ex, limit);
            }
            if (work.ReadWithoutLock is { HasChanged: true })
            {
                throw new SqliteFileChangedException();
            }

            return new TableRows
            {
                Columns = info.Columns.Select((column, i) => new EditableColumn
                {
                    Name = column.Name,
                    DataTypeName = column.TypeName,
                    Category = SqliteCellValue.CategoryOf(kinds[i], column.DeclaredType),
                    IsNullable = column.IsNullable && column.KeyPosition is null,
                    KeyPosition = column.KeyPosition,
                    HasDefault = column.HasDefault || column.IsRowNumber || column.IsGenerated,
                    ReadOnly = column.IsGenerated ? ColumnReadOnlyReason.Generated : null
                }).ToList(),
                HasPrimaryKey = info.IsEditable && readOnlyReason is null,
                ReadOnlyReason = readOnlyReason,
                Rows = rows,
                HasMore = hasMore
            };
        }

        // maxRows + 1 only tells "more than" from "exactly". Without a key the rows come in the order of their numbers, which is how SQLite keeps them.
        internal static string SelectSql(SqliteEditTable info, string? filter, int maxRows)
        {
            var select = new StringBuilder();
            select.Append("SELECT ").Append(string.Join(", ", info.Columns.Select(column => column.Quoted))).Append("\nFROM ").Append(info.Quoted);
            if (filter is not null)
            {
                // On its own lines, so a -- comment at the end of the filter can't hide the closing bracket.
                select.Append("\nWHERE (\n").Append(filter).Append("\n)");
            }
            if (info.IsEditable)
            {
                select.Append("\nORDER BY ").Append(string.Join(", ", info.KeyColumns.Select(column => column.Quoted)));
            }
            return select.Append(CultureInfo.InvariantCulture, $"\nLIMIT {maxRows + 1}").ToString();
        }

        private static TableRow ReadRow(sqlite3_stmt statement, SqliteEditTable info, int maxValueChars, SqliteCellKinds[] kinds)
        {
            var values = new string?[info.Columns.Count];
            List<int>? cut = null;
            for (var i = 0; i < values.Length; i++)
            {
                (var text, var kind) = Show(statement, i, info.Columns[i], maxValueChars);
                kinds[i] |= kind;
                if (text?.Length > maxValueChars)
                {
                    // Not between the two halves of a character outside the BMP.
                    text = text[..(char.IsHighSurrogate(text[maxValueChars - 1]) ? maxValueChars - 1 : maxValueChars)];
                    (cut ??= []).Add(i);
                }
                values[i] = text;
            }
            return new TableRow { Values = values, Cut = cut };
        }

        // The value as the tab shows it, or more than maxValueChars of it: a value that will be cut isn't copied as a whole first.
        private static (string? Text, SqliteCellKinds Kind) Show(sqlite3_stmt statement, int i, SqliteEditColumn column, int maxValueChars)
        {
            var type = raw.sqlite3_column_type(statement, i);
            // At most three bytes for each of UTF-16's units, and at least one character for each byte of a blob, so this is longer than maxValueChars for
            // certain.
            var enough = 3 * (maxValueChars + 1);
            if (type is raw.SQLITE_TEXT or raw.SQLITE_BLOB && raw.sqlite3_column_bytes(statement, i) > enough)
            {
                var start = raw.sqlite3_column_blob(statement, i)[..enough];
                return type == raw.SQLITE_TEXT ? (Encoding.UTF8.GetString(start), SqliteCellKinds.Text) : (SqliteSqlLiteral.Blob(start), SqliteCellKinds.Blob);
            }
            return ValueOf(statement, i) is not { } value ? (null, SqliteCellKinds.None)
                : (SqliteEditValue.Show(column, value), value.Kind switch
                {
                    SqliteValueKind.Integer or SqliteValueKind.Real => SqliteCellKinds.Number,
                    SqliteValueKind.Blob => SqliteCellKinds.Blob,
                    _ => SqliteCellKinds.Text
                });
        }

        // Null for NULL.
        internal static SqliteValue? ValueOf(sqlite3_stmt statement, int i)
        {
            switch (raw.sqlite3_column_type(statement, i))
            {
                case raw.SQLITE_INTEGER:
                    return new(SqliteValueKind.Integer, Integer: raw.sqlite3_column_int64(statement, i));
                case raw.SQLITE_FLOAT:
                    return new(SqliteValueKind.Real, Real: raw.sqlite3_column_double(statement, i));
                case raw.SQLITE_TEXT:
                    // The size first: see SqliteCellValue.
                    _ = raw.sqlite3_column_bytes(statement, i);
                    var text = raw.sqlite3_column_blob(statement, i);
                    return Utf8.IsValid(text) ? new(SqliteValueKind.Text, Text: Encoding.UTF8.GetString(text)) : new(SqliteValueKind.InvalidText, Bytes: text.ToArray());
                case raw.SQLITE_BLOB:
                    return new(SqliteValueKind.Blob, Bytes: raw.sqlite3_column_blob(statement, i).ToArray());
                default:
                    return null;
            }
        }

        // ---- Script ----

        public async Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            try
            {
                return await RunAsync(write: false, work =>
                {
                    var info = SqliteEditTable.Read(work, schema, table);
                    SqliteTableEdits.Validate(info, changes);
                    return SqliteTableEdits.Script(info, changes);
                }, ct);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException(ScriptTookTooLong, ex);
            }
        }

        private const string ScriptTookTooLong = "Reading the table took too long: other SQLite queries on this server had to end first. Try again in a moment.";

        // ---- Apply ----

        // Where an apply is. Written by the work's thread, read when it is over or was given up.
        private sealed class Progress
        {
            private volatile int _changeIndex = -1;
            private volatile bool _committing;

            internal int? ChangeIndex
            {
                get => _changeIndex < 0 ? null : _changeIndex;
                set => _changeIndex = value ?? -1;
            }

            internal bool Started => _changeIndex >= 0 || _committing;

            internal bool Committing
            {
                get => _committing;
                set => _committing = value;
            }
        }

        public async Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            var progress = new Progress();
            try
            {
                return await RunAsync(write: true, work => Apply(work, schema, table, changes, progress), ct);
            }
            catch (TimeoutException ex)
            {
                // SqliteWork.Commit lets nothing be saved once the time is up. Before the first change it is about none of them.
                throw progress.Started ? new TableChangeFailedException(progress.ChangeIndex, TookTooLong) : new InvalidScriptException(TookTooLong, ex);
            }
            catch (ChangesKeptException ex)
            {
                ct.ThrowIfCancellationRequested();
                // The same, unless SQLite was already saving: a disk that doesn't answer.
                throw progress.Committing ? new TableChangeFailedException(null, NotConfirmed, null, mayBeSaved: true)
                    : progress.Started ? new TableChangeFailedException(progress.ChangeIndex, ex.Message)
                    : ex;
            }
        }

        // An error undoes everything: the connection closes with its transaction still open.
        private static int Apply(SqliteWork work, string schema, string table, IReadOnlyList<TableChange> changes, Progress progress)
        {
            // The write lock comes first, so the table can't change between the look at it and the last statement. A locked file is an error here,
            // about no change: it reaches the user as it is, with its hint.
            // Without the right to write the file, SQLite would refuse the first change instead.
            if (raw.sqlite3_db_readonly(work.Database, SqliteSchemaReader.MainSchema) != 0)
            {
                throw new InvalidScriptException(NotWritable);
            }
            work.Execute(SqliteTableEdits.Begin);
            var info = SqliteEditTable.Read(work, schema, table);
            SqliteTableEdits.Validate(info, changes);
            var affected = 0;
            try
            {
                foreach (var statement in SqliteTableEdits.Statements(info, changes, literals: false))
                {
                    // Each is short, so SQLite wouldn't ask whether to stop.
                    work.ThrowIfMustStop();
                    progress.ChangeIndex = statement.ChangeIndex;
                    affected += Run(work, statement);
                }
                progress.ChangeIndex = null;
                progress.Committing = true;
                work.Execute("COMMIT");
                return affected;
            }
            // Stop and the time limit are for the caller.
            catch (SqliteFileException ex) when (ex.SqliteErrorCode != raw.SQLITE_INTERRUPT)
            {
                // A disk that failed while SQLite was saving: nobody knows how far it came.
                throw progress.Committing && ex.SqliteErrorCode == raw.SQLITE_IOERR ? new TableChangeFailedException(null, NotConfirmed, null, mayBeSaved: true)
                    : new TableChangeFailedException(progress.ChangeIndex, ex.Message, ex);
            }
        }

        private static int Run(SqliteWork work, SqliteEditStatement statement)
        {
            var sql = Encoding.UTF8.GetBytes(statement.Sql);
            var limit = work.Options.MaxValueBytes;
            try
            {
                limit = SqliteValueLimit.Set(work, sql, "");
                using var prepared = work.Prepare(sql, 0, out _);
                for (var i = 0; i < statement.Parameters.Count; i++)
                {
                    work.Must(Bind(prepared, i + 1, statement.Parameters[i]));
                }
                work.SetWrites(prepared);
                work.Must(raw.sqlite3_step(prepared));
                work.Finish(prepared);
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_TOOBIG)
            {
                throw SqliteValueLimit.TooBig(ex, limit);
            }
            // Every statement is about one row. None: the row was changed or deleted since it was loaded, or a trigger left it out
            // (RAISE(IGNORE)), which SQLite doesn't tell apart. What triggers and foreign keys change isn't counted.
            return raw.sqlite3_changes(work.Database) == 1 ? 1
                : throw new TableChangeFailedException(statement.ChangeIndex, statement.Kind == TableChangeKind.Insert ? RowNotTaken : RowChanged);
        }

        internal static int Bind(sqlite3_stmt prepared, int index, SqliteValue value) => value.Kind switch
        {
            SqliteValueKind.Integer => raw.sqlite3_bind_int64(prepared, index, value.Integer),
            SqliteValueKind.Real => raw.sqlite3_bind_double(prepared, index, value.Real),
            SqliteValueKind.Blob => raw.sqlite3_bind_blob(prepared, index, value.Bytes),
            // As bytes with their number: a zero character in the text doesn't end it.
            SqliteValueKind.InvalidText => raw.sqlite3_bind_text(prepared, index, (ReadOnlySpan<byte>)value.Bytes),
            _ => raw.sqlite3_bind_text(prepared, index, (ReadOnlySpan<byte>)Encoding.UTF8.GetBytes(value.Text))
        };

        internal const string RowChanged = "The row was changed or deleted since it was loaded, or a trigger of the table left it out. Nothing was saved; reload and try again.";
        internal const string RowNotTaken = "SQLite didn't save the new row: a trigger of the table left it out. Nothing was saved.";
        internal static readonly string TookTooLong = string.Create(CultureInfo.InvariantCulture,
            $"The changes took longer than {UsualTimeout.TotalSeconds:0} seconds and were stopped; other SQLite queries on this server had to end first, another program or user was reading the file, or a trigger takes long.");

        // The UI adds what to do. No inner exception goes with it: its text would be shown instead.
        internal const string NotConfirmed = "The server didn't confirm that it saved the changes: its disk failed or didn't answer.";
    }
}

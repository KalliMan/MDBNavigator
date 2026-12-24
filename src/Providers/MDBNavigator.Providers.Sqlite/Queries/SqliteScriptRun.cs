using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;

namespace MDBNavigator.Providers.Sqlite
{
    // The statements of one run, on the thread of its SqliteWork. Uses the library's own calls instead of the driver's commands: those
    // run a text to its end at once, can't be stopped in between, and don't tell a column's declared type apart from a guess.
    internal sealed class SqliteScriptRun
    {
        // Values of this size or less are always read whole: numbers, short text. Only big values are cut.
        private const int SmallValueBytes = 1024;

        // A batch is sent when it has batchSize rows or its values reach this many bytes.
        private const int BatchTargetBytes = 1024 * 1024;

        private static readonly FrozenSet<string> ChangesRows = new[] { "INSERT", "UPDATE", "DELETE", "REPLACE", "WITH" }.ToFrozenSet(StringComparer.Ordinal);

        private readonly SqliteWork _work;
        private readonly ChannelWriter<QueryStreamItem> _items;
        private readonly int _batchSize;
        private readonly int? _timeoutSeconds;
        private readonly int? _maxRows;
        private readonly long _maxRowBytes;
        private int _nextResultSetIndex;

        // The end of a statement that was over when Stop came, too late for the channel: its last rows and its StatementFinished. Read only when
        // the work is over.
        private readonly List<QueryStreamItem> _unsent = [];
        public IReadOnlyList<QueryStreamItem> Unsent => _unsent;

        public SqliteScriptRun(SqliteWork work, ChannelWriter<QueryStreamItem> items, int batchSize, int? timeoutSeconds, int? maxRows, int? maxRowBytes)
        {
            _work = work;
            _items = items;
            _batchSize = batchSize;
            _timeoutSeconds = timeoutSeconds;
            _maxRows = maxRows;
            // Without QueryExecution:MaxRowBytes too: a blob takes four times its size in this process on its way to the browser, and a
            // row can have many.
            _maxRowBytes = Math.Min(maxRowBytes ?? int.MaxValue, work.Options.MaxValueBytes);
        }

        public void Run(IReadOnlyList<SqliteStatement> statements)
        {
            if (statements.Any(statement => SqliteSchemaLimit.Guard.Watches(statement.FirstWord)))
            {
                _work.SchemaGuard?.Look();
            }
            for (var index = 0; index < statements.Count; index++)
            {
                var statement = statements[index];
                Send(new StatementStarted { StatementIndex = index, StatementCount = statements.Count, Line = statement.Line, Offset = statement.Offset });
                StatementFinished finished;
                try
                {
                    finished = Run(statement, index);
                }
                // A half-changed file can also look like a damaged one.
                catch (SqliteException) when (_work.ReadWithoutLock is { HasChanged: true })
                {
                    throw new SqliteFileChangedException();
                }
                if (_work.ReadWithoutLock is { HasChanged: true })
                {
                    throw new SqliteFileChangedException();
                }
                SendOrKeep(finished);
            }
        }

        private StatementFinished Run(SqliteStatement statement, int index)
        {
            var clock = Stopwatch.StartNew();
            _work.StartClock(_timeoutSeconds);
            _work.ThrowIfMustStop();
            var sql = Encoding.UTF8.GetBytes(statement.Text);
            // Until SqliteValueLimit has lowered it. A text in the script that is over this limit fails there already.
            var maxValueBytes = _work.Options.MaxValueBytes;

            long rows = 0;
            var hasResult = false;
            var changesRows = false;
            var guard = SqliteSchemaLimit.Guard.Watches(statement.FirstWord) ? _work.SchemaGuard : null;
            guard?.Begin();
            // What it explains may be a CREATE or ALTER, which SQLite would refuse without the guard.
            var onlyExplains = statement.FirstWord == "EXPLAIN";
            if (onlyExplains)
            {
                _work.MayChangeSchema = true;
            }
            try
            {
                maxValueBytes = SqliteValueLimit.Set(_work, sql, statement.FirstWord);
                using (var prepared = _work.Prepare(sql, 0, out var rest))
                {
                    // SQLite prepares one statement and says where it ended. The splitter follows SQLite's rule, so nothing is left; if
                    // something ever were, it must not be skipped without a word.
                    if (rest.Length > 0)
                    {
                        throw new InvalidScriptException("SQLite ended this statement earlier than the app did, so it was not run. Put the statements into separate runs.");
                    }
                    if (onlyExplains && raw.sqlite3_stmt_isexplain(prepared) == 0)
                    {
                        throw new InvalidScriptException("SQLite doesn't take this statement for an EXPLAIN, as the app did, so it was not run.");
                    }
                    _work.SetWrites(prepared);
                    hasResult = raw.sqlite3_column_count(prepared) > 0;
                    changesRows = raw.sqlite3_stmt_readonly(prepared) == 0 && ChangesRows.Contains(statement.FirstWord);
                    if (hasResult)
                    {
                        rows = ReadResult(prepared, index);
                    }
                    else
                    {
                        _work.Must(raw.sqlite3_step(prepared));
                    }
                    _work.Finish(prepared);
                }
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_TOOBIG)
            {
                throw SqliteValueLimit.TooBig(ex, maxValueBytes);
            }
            if (onlyExplains)
            {
                _work.MayChangeSchema = false;
            }
            guard?.End(statement.FirstWord, sql.Length);

            return new StatementFinished
            {
                StatementIndex = index,
                Line = statement.Line,
                Offset = statement.Offset,
                RowCount = rows,
                ResultSetCount = hasResult ? 1 : 0,
                // Known once the statement is closed.
                RecordsAffected = changesRows ? raw.sqlite3_changes(_work.Database) : -1,
                ElapsedMs = clock.ElapsedMilliseconds
            };
        }

        private long ReadResult(sqlite3_stmt prepared, int index)
        {
            var count = raw.sqlite3_column_count(prepared);
            var resultSetIndex = _nextResultSetIndex++;
            var kinds = new SqliteCellKinds[count];
            var batch = new List<object?[]>(_batchSize);
            long batchBytes = 0;
            var batchIndex = 0;
            long rows = 0;
            var more = Step(prepared);
            while (more)
            {
                var row = new object?[count];
                long rowBytes = 0;
                for (var i = 0; i < count; i++)
                {
                    (row[i], var kind, var bytes) = SqliteCellValue.Read(prepared, i, _maxRowBytes - rowBytes, SmallValueBytes);
                    kinds[i] |= kind;
                    rowBytes += bytes;
                }
                batch.Add(row);
                batchBytes += rowBytes;
                rows++;

                // One more row is read only to learn whether the result is longer; it is not sent.
                more = Step(prepared);
                if (rows == _maxRows)
                {
                    break;
                }
                if (more && (batch.Count == _batchSize || batchBytes >= BatchTargetBytes))
                {
                    SendBatch(isLast: false);
                }
            }
            SendBatch(isLast: true);
            return rows;

            // A longer result simply isn't read further. Nothing is lost with it: SQLite makes all changes of an UPDATE ... RETURNING
            // before it gives the first row.
            void SendBatch(bool isLast)
            {
                var item = new QueryBatch
                {
                    StatementIndex = index,
                    ResultSetIndex = resultSetIndex,
                    IsFirstBatch = batchIndex == 0,
                    IsLastBatch = isLast,
                    BatchIndex = batchIndex,
                    Columns = batchIndex == 0 ? Columns(prepared, kinds) : null,
                    Rows = batch.ToArray(),
                    Truncated = isLast && more
                };
                if (isLast && !more)
                {
                    // SQLite is through, and has saved what the statement changed. A result that is cut is saved only when it is closed: Stop still
                    // comes in time for that one.
                    SendOrKeep(item);
                }
                else
                {
                    Send(item);
                }
                batchIndex++;
                batch.Clear();
                batchBytes = 0;
            }
        }

        private bool Step(sqlite3_stmt prepared)
        {
            var result = raw.sqlite3_step(prepared);
            _work.Must(result);
            return result == raw.SQLITE_ROW;
        }

        private static ColumnInfo[] Columns(sqlite3_stmt prepared, SqliteCellKinds[] kinds)
            => kinds.Select((kind, i) =>
            {
                // Null for an expression.
                var declared = raw.sqlite3_column_decltype(prepared, i).utf8_to_string() ?? "";
                return new ColumnInfo(raw.sqlite3_column_name(prepared, i).utf8_to_string(), SqliteCellValue.CategoryOf(kind, declared), declared);
            }).ToArray();

        // For the end of a statement that is over: Stop comes too late for it, so it must be told. The next Send ends the run.
        private void SendOrKeep(QueryStreamItem item)
        {
            try
            {
                Send(item);
            }
            catch (OperationCanceledException)
            {
                _unsent.Add(item);
            }
        }

        // Waits while the browser is slower than the query. Stop ends the wait.
        private void Send(QueryStreamItem item)
        {
            _work.Stopping.ThrowIfCancellationRequested();
            if (!_items.TryWrite(item))
            {
                _items.WriteAsync(item, _work.Stopping).AsTask().GetAwaiter().GetResult();
            }
        }
    }
}

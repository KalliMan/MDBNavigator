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

        // What the app puts in front of a statement to count its values (LimitValues).
        private static readonly byte[] Explain = "EXPLAIN "u8.ToArray();

        // The instructions of SQLite's own program for a statement that can leave a value of any size behind: https://sqlite.org/opcode.html.
        private static readonly FrozenSet<string> KeepsAValue = new[]
        {
            "Column", "VColumn", "Function", "PureFunc", "Concat", "Cast", "Copy", "AggStep", "AggStep1", "AggInverse", "AggValue", "AggFinal",
            "MakeRecord", "RowData", "SorterData", "Insert", "IdxInsert", "SorterInsert",
        }.ToFrozenSet(StringComparer.Ordinal);

        // Functions whose time grows with the square of their values, so that no limit but a small one helps. MaxQuadraticBytes is how long
        // a value may be in a statement that calls one of them, less when it calls several. json_patch of two objects of 36 KB took 0.16 seconds.
        private static readonly FrozenSet<string> Quadratic = new[] { "json_patch", "jsonb_patch", "geopoly_overlap", "geopoly_within" }.ToFrozenSet(StringComparer.Ordinal);
        private const int MaxQuadraticBytes = 100_000;

        // LIKE and GLOB can try a pattern of 250 bytes at each character. As many times slower than others as this, about. GLOB counts
        // more: a class of characters is gone through one by one at each place, and several calls for one row run without a stop between.
        private const int LikeWeight = 10;
        private const int GlobWeight = 25;

        private static readonly FrozenSet<string> ChangesRows = new[] { "INSERT", "UPDATE", "DELETE", "REPLACE", "WITH" }.ToFrozenSet(StringComparer.Ordinal);

        private readonly SqliteWork _work;
        private readonly ChannelWriter<QueryStreamItem> _items;
        private readonly int _batchSize;
        private readonly int? _timeoutSeconds;
        private readonly int? _maxRows;
        private readonly long _maxRowBytes;
        private int _nextResultSetIndex;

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
                Send(finished);
            }
        }

        private StatementFinished Run(SqliteStatement statement, int index)
        {
            var clock = Stopwatch.StartNew();
            _work.StartClock(_timeoutSeconds);
            var sql = Encoding.UTF8.GetBytes(statement.Text);
            // Until LimitValues has lowered it. A text in the script that is over this limit fails there already.
            var maxValueBytes = _work.Options.MaxValueBytes;

            long rows = 0;
            var hasResult = false;
            var changesRows = false;
            try
            {
                maxValueBytes = LimitValues(statement, sql);
                using (var prepared = _work.Prepare(sql, 0, out var rest))
                {
                    // SQLite prepares one statement and says where it ended. The splitter follows SQLite's rule, so nothing is left; if
                    // something ever were, it must not be skipped without a word.
                    if (rest.Length > 0)
                    {
                        throw new InvalidScriptException("SQLite ended this statement earlier than the app did, so it was not run. Put the statements into separate runs.");
                    }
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
                }
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_TOOBIG)
            {
                // The limit also counts a whole row while it is sorted or grouped.
                throw new SqliteFileException($"{ex.Message}. A value, or a row that is sorted or grouped, may have up to {CutCellText.Size(maxValueBytes)} in this statement: "
                    + "this server's Sqlite:MaxValueBytes, or less with many columns, LIKE, GLOB or other function calls (Sqlite:MaxMemoryBytes).", raw.SQLITE_TOOBIG);
            }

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

        // SQLite calls the work's check only between rows. What a statement does for one row, or without any, it does in one go: 2,000
        // columns of 9 MB each took 18 GB before the check was called once. So the values get a limit that keeps all of them together
        // within the memory limit. The program that EXPLAIN lists tells how many there can be; EXPLAIN doesn't run it.
        // The same number bounds the time of one go, which nothing can interrupt: functions that take longer than others for a value count more.
        private int LimitValues(SqliteStatement statement, byte[] sql)
        {
            var database = _work.Database;
            raw.sqlite3_limit(database, raw.SQLITE_LIMIT_LENGTH, _work.Options.MaxValueBytes);
            if (statement.FirstWord == "EXPLAIN")
            {
                // It only lists a program, and there is no EXPLAIN of an EXPLAIN.
                return _work.Options.MaxValueBytes;
            }
            long values = 0;
            var quadratic = 0;
            using (var program = _work.Prepare((byte[])[.. Explain, .. sql], Explain.Length, out _))
            {
                int result;
                while ((result = raw.sqlite3_step(program)) == raw.SQLITE_ROW)
                {
                    if (KeepsAValue.Contains(raw.sqlite3_column_text(program, 1).utf8_to_string()))
                    {
                        var (function, arguments) = Called(raw.sqlite3_column_text(program, 5).utf8_to_string());
                        // The JSON functions go through the whole text for each path they are given.
                        values += function.StartsWith("json", StringComparison.Ordinal) ? Math.Max(arguments, 1)
                            : function == "like" ? LikeWeight : function == "glob" ? GlobWeight : 1;
                        quadratic += Quadratic.Contains(function) ? 1 : 0;
                    }
                }
                _work.Must(result);
            }
            var limit = (int)Math.Min(_work.Options.MaxValueBytes, _work.Options.MaxMemoryBytes / Math.Max(values, 1));
            if (quadratic > 0)
            {
                limit = Math.Min(limit, MaxQuadraticBytes / quadratic);
            }
            raw.sqlite3_limit(database, raw.SQLITE_LIMIT_LENGTH, limit);
            return limit;
        }

        // "json_extract(3)", as EXPLAIN writes a call: the name and the number of arguments. Empty for an instruction that calls nothing.
        internal static (string Function, int Arguments) Called(string? operand)
        {
            var open = operand?.IndexOf('(') ?? -1;
            return open > 0 && operand!.EndsWith(')') && int.TryParse(operand.AsSpan(open + 1, operand.Length - open - 2), out var arguments)
                ? (operand[..open], arguments) : ("", 0);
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
                Send(new QueryBatch
                {
                    StatementIndex = index,
                    ResultSetIndex = resultSetIndex,
                    IsFirstBatch = batchIndex == 0,
                    IsLastBatch = isLast,
                    BatchIndex = batchIndex,
                    Columns = batchIndex == 0 ? Columns(prepared, kinds) : null,
                    Rows = batch.ToArray(),
                    Truncated = isLast && more
                });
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

using MDBNavigator.Providers.Abstractions.Schema;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // The columns of views and virtual tables, for autocomplete. SQLite works them out when it is asked: a view's from SQL that somebody else
    // wrote, a virtual table's by starting its module. Both can fail, and both can take memory and time that nothing can stop, so they
    // run as a user's query does (SqliteWork), and the list goes out without those that aren't there in time.
    internal sealed class SqliteViewColumns
    {
        // Of all views' texts together. A larger file's other views are listed without columns.
        internal const int MaxTexts = 10_000_000;

        // SQLite's answers about the view, not about the request or the server. Everything else ends the work.
        private static bool IsAboutTheView(SqliteException error)
            => error.SqliteErrorCode is not (raw.SQLITE_INTERRUPT or raw.SQLITE_NOMEM or raw.SQLITE_BUSY);

        private readonly SqliteCompletion.Tables _tables;
        private readonly Dictionary<string, int> _known;
        // Asked without success, or they read one of these.
        private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
        private readonly Lock _lock = new();
        // Under _lock: the thread can still be in its last call when the list goes out.
        private Dictionary<string, List<CompletionColumn>> _columns = new(StringComparer.Ordinal);
        private bool _isCut;
        private int _left;

        private SqliteViewColumns(SqliteCompletion.Tables tables)
        {
            _tables = tables;
            _left = SqliteCompletion.MaxColumns - tables.Columns.Values.Sum(columns => columns.Count);
            // Only those with short names and types, because SQLite keeps both again for each column of each view that reads them: a type of
            // 200 KB, which 2,000 columns of one view had, needed 1.5 GB.
            _known = tables.Columns.Where(table => table.Value.All(column => IsShort(column.Name) && IsShort(column.DataType)))
                .ToDictionary(table => SqliteViewSizes.Key(table.Key), table => table.Value.Count, StringComparer.Ordinal);
        }

        private static bool IsShort(string text) => text.Length <= SqliteCompletion.MaxText;

        // time: after that the caller goes on. The thread ends at the next question SQLite asks, and keeps its place until then.
        // IsCut: the limit of columns was reached. IsForNow: a later try may find more.
        internal static async Task<(IReadOnlyDictionary<string, List<CompletionColumn>> Columns, bool IsCut, bool IsForNow)> ReadAsync(SqliteWorkReads reads,
            SqliteCompletion.Tables tables, TimeSpan time, CancellationToken ct)
        {
            var views = new SqliteViewColumns(tables);
            // Only when a place is free now: the list is wanted while somebody types, and a user's query must not wait behind it for long.
            if (SqliteWork.TryStart(reads.Places, reads.Folder, reads.Database, views.Read) is not { } work)
            {
                return (views._columns, false, true);
            }

            var isForNow = true;
            try
            {
                await work.Done.WaitAsync(time, ct);
                isForNow = false;
            }
            catch (Exception)
            {
                // Too late, or the work failed: too much memory, a file that is gone. The tables are there, and what was read so far.
            }
            finally
            {
                if (!work.Done.IsCompleted)
                {
                    work.Stop();
                }
            }
            // Nobody wants the list any more.
            ct.ThrowIfCancellationRequested();
            lock (views._lock)
            {
                var columns = views._columns;
                views._columns = [];
                return (columns, views._isCut, isForNow);
            }
        }

        // On the work's thread.
        private void Read(SqliteWork work)
        {
            using var statement = work.Prepare("SELECT name, type FROM temp.pragma_table_xinfo(?1) WHERE hidden <> 1"u8, 0, out _);
            SqliteVirtualTable.SwitchOff(work.Database);
            foreach (var name in _tables.Virtual)
            {
                work.Stopping.ThrowIfCancellationRequested();
                Ask(work, statement, name);
            }
            // Whatever else ends the loop ends the work, and closes the connection.
            SqliteVirtualTable.SwitchOnViews(work.Database);

            if (_tables.HasOwnTables)
            {
                foreach (var (name, count) in SqliteViewSizes.OwnTables)
                {
                    _known.TryAdd(name, count);
                }
            }
            // Those without known columns too, so that nobody asks a view that reads one.
            var names = _tables.TableNames.Select(SqliteViewSizes.Key).Concat(_tables.HasOwnTables ? SqliteViewSizes.OwnTables.Keys : []);
            foreach (var view in SqliteViewSizes.Readable(Texts(work), names, work.Stopping))
            {
                work.Stopping.ThrowIfCancellationRequested();
                if (_left == 0)
                {
                    lock (_lock)
                    {
                        _isCut = true;
                    }
                    return;
                }
                if (view.Reads.Any(read => _failed.Contains(read.Key)))
                {
                    _failed.Add(SqliteViewSizes.Key(view.Name));
                }
                else if (view.Reads.All(read => _known.ContainsKey(read.Key)) && view.IsSmall(key => _known[key]))
                {
                    Ask(work, statement, view.Name);
                }
            }
        }

        private List<(string Name, string Sql)> Texts(SqliteWork work)
        {
            var texts = new List<(string, string)>();
            using var statement = work.Prepare("SELECT name, coalesce(sql, '') FROM sqlite_schema WHERE type = 'view' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\'"u8, 0, out _);
            var left = MaxTexts;
            int result;
            while ((result = raw.sqlite3_step(statement)) == raw.SQLITE_ROW)
            {
                work.Stopping.ThrowIfCancellationRequested();
                left -= raw.sqlite3_column_bytes(statement, 1);
                if (left < 0)
                {
                    return texts;
                }
                texts.Add((raw.sqlite3_column_text(statement, 0).utf8_to_string(), raw.sqlite3_column_text(statement, 1).utf8_to_string()));
            }
            work.Must(result);
            return texts;
        }

        private void Ask(SqliteWork work, sqlite3_stmt statement, string name)
        {
            var key = SqliteViewSizes.Key(name);
            var columns = new List<CompletionColumn>();
            var isShort = true;
            try
            {
                work.Must(raw.sqlite3_bind_text(statement, 1, name));
                int result;
                while ((result = raw.sqlite3_step(statement)) == raw.SQLITE_ROW)
                {
                    var column = new CompletionColumn { Name = Text(0), DataType = Text(1) };
                    isShort &= IsShort(column.Name) && IsShort(column.DataType);
                    columns.Add(column);
                }
                work.Must(result);
            }
            catch (SqliteException ex) when (IsAboutTheView(ex))
            {
                // A table or function that it needs isn't there, or the virtual table's module isn't.
                _failed.Add(key);
                return;
            }
            finally
            {
                _ = raw.sqlite3_reset(statement);
            }

            if (isShort)
            {
                _known.TryAdd(key, columns.Count);
            }
            lock (_lock)
            {
                _isCut |= columns.Count > _left;
                _columns.TryAdd(name, columns.Take(_left).ToList());
                _left -= Math.Min(_left, columns.Count);
            }

            // One that is too long is only counted, not copied: an expression without a name is called what it says.
            string Text(int column) => raw.sqlite3_column_bytes(statement, column) <= 4 * SqliteCompletion.MaxText
                ? raw.sqlite3_column_text(statement, column).utf8_to_string() : new string('?', SqliteCompletion.MaxText + 1);
        }
    }
}

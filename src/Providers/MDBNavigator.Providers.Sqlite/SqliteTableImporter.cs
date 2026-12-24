using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using SQLitePCL;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // Writes the rows of a file into a table, as they arrive: SqliteImportColumn makes a value of each text, and SqliteTableFill adds the rows. The
    // work has a thread of its own (SqliteWork), and SqliteRowPipe brings it the rows. CREATE TABLE and all rows are one transaction.
    internal sealed class SqliteTableImporter : ITableImporter
    {
        // How long a script, or the wait for a free place, may take: as the calls of Edit Data.
        internal static readonly TimeSpan UsualTimeout = SqliteTableEditor.UsualTimeout;

        // How long the import may wait for the browser, all in all. Nobody else can write the file meanwhile, and in most files nobody can read
        // it either once the first 2 MB are written.
        internal static readonly TimeSpan UsualPatience = TimeSpan.FromMinutes(5);

        private readonly SqliteFolder _folder;
        private readonly SqliteWorkPlaces _places;
        private readonly string? _database;

        // database: null for a client without one (the connect test), which imports nothing.
        public SqliteTableImporter(SqliteFolder folder, SqliteWorkPlaces places, string? database)
        {
            _folder = folder;
            _places = places;
            _database = database;
        }

        // Others only in a test: the messages name the usual ones.
        internal TimeSpan Timeout { get; init; } = UsualTimeout;
        internal TimeSpan Patience { get; init; } = UsualPatience;
        internal TimeSpan? SavePatience { get; init; }

        // ---- The script ----

        // The rows take the same checks as Import's. The file is opened to read.
        public async Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
        {
            var database = Check(spec);
            try
            {
                return await SqliteWork.RunAsync(_places, _folder, database, write: false, work =>
                {
                    var (columns, orAbort) = Columns(work, spec);
                    if (spec.Mode == TableImportMode.Create)
                    {
                        // Not run: SQLite says already now what speaks against the table, such as a name that is taken or that it keeps for itself.
                        Make(() => work.Prepare(Encoding.UTF8.GetBytes(SqliteTableImportSql.CreateTable(spec.Table, columns)), 0, out _).Dispose());
                    }
                    var values = rows.Select((row, i) => Read(columns, row, i + 1)).ToList();
                    return SqliteTableImportSql.Script(spec.Table, columns, values, moreRows, spec.Mode == TableImportMode.Create, orAbort, work.Options.MaxMemoryBytes);
                }, Timeout, ct);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException(NoFreePlace, ex);
            }
        }

        // ---- The import ----

        internal const string TookTooLongToArrive = "The file took too long to arrive: the import had waited 5 minutes for it, and nobody else can write the SQLite file meanwhile.";

        internal static readonly string NoFreePlace = string.Create(CultureInfo.InvariantCulture,
            $"The import waited {UsualTimeout.TotalSeconds:0} seconds for a free place: other SQLite queries on this server had to end first. Try again in a moment.");

        public async Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default)
        {
            var database = Check(spec);
            ct.ThrowIfCancellationRequested();
            var pipe = new SqliteRowPipe();
            var count = 0L;
            var work = await StartAsync(database, work => Write(work, spec, pipe, out count), ct);
            // Not awaited before the work is over: an error of the database ends the import at once.
            var reading = pipe.FillAsync(rows, work.Done, ct);
            try
            {
                await Task.WhenAny(work.Done, Task.Delay(System.Threading.Timeout.Infinite, ct));
                await work.EndAsync();
                // Over: the count, also when Stop came after the rows were saved, or the error.
                await work.Done;
                return count;
            }
            // SQLite didn't answer to Stop in time, but hadn't begun to save, and won't any more.
            catch (ChangesKeptException) when (!work.MayHaveSaved && ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            // The rows are there. Only the closing of the file failed or takes too long.
            catch (Exception) when (work.HasSaved)
            {
                return count;
            }
            // Whatever a stopped import throws.
            catch (Exception ex) when (ct.IsCancellationRequested && ex is not ChangesKeptException)
            {
                throw new OperationCanceledException(null, ex, ct);
            }
            finally
            {
                // The caller reads the rest of the upload itself.
                await reading;
            }
        }

        private async Task<SqliteWork> StartAsync(string database, Action<SqliteWork> body, CancellationToken ct)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(Timeout);
            try
            {
                return await SqliteWork.StartAsync(_places, _folder, database, true, body, null, deadline.Token);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new InvalidScriptException(NoFreePlace, ex);
            }
        }

        // On the work's thread. count: set before the rows are saved, so that it is right as soon as SqliteWork.HasSaved says so.
        // An error before the first row passes as it is, for a request that can't be done or a locked file.
        private void Write(SqliteWork work, TableImportSpec spec, SqliteRowPipe pipe, out long count)
        {
            count = 0;
            using var fill = SavePatience is { } patience ? new SqliteTableFill(work) { SavePatience = patience } : new SqliteTableFill(work);
            var saving = false;
            try
            {
                fill.Begin();
                var (columns, orAbort) = Columns(work, spec);
                if (spec.Mode == TableImportMode.Create)
                {
                    Make(() => fill.Create(SqliteTableImportSql.CreateTable(spec.Table, columns)));
                }
                fill.OpenRows(spec.Table, columns.Select(column => column.Edit.Name).ToList(), orAbort);
                foreach (var row in pipe.Read(work, Patience, TookTooLongToArrive))
                {
                    fill.Add(Read(columns, row, fill.Rows + 1));
                }
                saving = true;
                count = fill.Rows;
                fill.Save();
            }
            // Stop is for the caller.
            catch (SqliteFileException ex) when (fill.IsOpen && ex.SqliteErrorCode != raw.SQLITE_INTERRUPT)
            {
                throw new TableImportFailedException(!saving && SqliteTableFill.IsAboutTheRow(ex) ? fill.Rows : null, null,
                    new SqliteErrorDescriber(allowWrites: true).Describe(ex) + (saving && ex.SqliteErrorCode == raw.SQLITE_CONSTRAINT ? DeferredHint : ""), ex);
            }
            catch (InvalidScriptException ex) when (fill.IsOpen)
            {
                throw new TableImportFailedException(null, null, ex.Message, ex);
            }
        }

        private const string DeferredHint = ". The table checks this only when all rows are in, so the line isn't known";

        // ---- Both ----

        // The columns that the rows go into. For an existing table after all checks of it.
        private static (List<SqliteImportColumn> Columns, bool OrAbort) Columns(SqliteWork work, TableImportSpec spec)
        {
            if (spec.Mode == TableImportMode.Append)
            {
                var table = SqliteEditTable.Read(work, spec.Schema, spec.Table);
                return (SqliteTableImportSql.ExistingColumns(spec, table), table.HasConflictRule);
            }
            return (SqliteTableImportSql.NewColumns(spec), false);
        }

        private static void Make(Action createTable)
        {
            try
            {
                createTable();
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_ERROR)
            {
                throw new InvalidScriptException($"The table can't be made: {ex.Message}. Choose another name.", ex);
            }
        }

        // One row's values, or its first problem. The text stays out of the message, which can reach the log.
        private static SqliteValue?[] Read(List<SqliteImportColumn> columns, string?[] texts, long row)
        {
            var values = new SqliteValue?[columns.Count];
            for (var i = 0; i < values.Length; i++)
            {
                (values[i], var problem) = columns[i].Read(texts[i]);
                if (problem is not null)
                {
                    throw new TableImportFailedException(row, columns[i].Edit.Name, problem + ".") { Value = texts[i] };
                }
            }
            return values;
        }

        // The name of the file to open, when the request can be done at all.
        private string Check(TableImportSpec spec)
        {
            if (!_places.Options.AllowWrites)
            {
                throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.ImportCsv);
            }
            SqliteIdentifier.QuoteInput(spec.Table, nameof(spec.Table));
            if (spec.Schema != SqliteSchemaReader.MainSchema)
            {
                throw new InvalidScriptException("A SQLite file has one schema: main.");
            }
            return _database ?? throw new InvalidOperationException("A SQLite import needs a database.");
        }
    }
}

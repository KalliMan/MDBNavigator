using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Sqlite
{
    // Writes a table of another database type into a file. What it becomes there is worked out first (SqliteTransferSql). Then as an import: SqliteRowPipe brings the rows to
    // the thread of a SqliteWork, and SqliteTableFill adds them, in one transaction with the CREATE TABLE. The file is locked only when the first rows are there.
    internal sealed class SqliteTransferWriter : ITableTransferWriter
    {
        // How long the other server may be silent before the next rows. Nobody else can write the file meanwhile.
        internal static readonly TimeSpan UsualPatience = TimeSpan.FromMinutes(1);
        internal const string SourceIsSilent = "The source sent no rows for a minute, and nobody else can write the SQLite file meanwhile, so the copy was stopped. Nothing was copied.";
        internal const string TargetChanged = "Someone changed the target table while the copy began. Nothing was copied. Try again.";

        private readonly SqliteFolder _folder;
        private readonly SqliteWorkPlaces _places;
        private readonly string? _database;

        // database: null for a client without one (the connect test), which copies nothing.
        public SqliteTransferWriter(SqliteFolder folder, SqliteWorkPlaces places, string? database)
        {
            _folder = folder;
            _places = places;
            _database = database;
        }

        // Others only in a test: the messages name the usual ones.
        internal TimeSpan Timeout { get; init; } = SqliteTableEditor.UsualTimeout;
        internal TimeSpan Patience { get; init; } = UsualPatience;
        internal TimeSpan? SavePatience { get; init; }

        // The file to write, when it can be done at all.
        private string Database()
            => !_places.Options.AllowWrites ? throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.CopyFromOtherTypes)
                : _database ?? throw new InvalidOperationException("A copy into SQLite needs a database.");

        // The file is opened to read.
        public async Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default)
        {
            var database = Database();
            try
            {
                return await SqliteWork.RunAsync(_places, _folder, database, write: false,
                    work => Plan(work, table, spec, _folder.CanWrite(database) ? null : SqliteTableFill.NotWritable).Review, Timeout, ct);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException(SqliteTableCopier.NoFreePlace, ex);
            }
        }

        public async Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
        {
            var database = Database();
            ct.ThrowIfCancellationRequested();
            var pipe = new SqliteRowPipe();
            var progress = new SqliteCopyProgress(onStarted, onProgress);
            IReadOnlyList<SharedColumn> wanted = [];
            return await SqliteFillingRun.RunAsync(_places, _folder, database, (SqliteWork work, Action<TableCopyResult> answer) => Copy(work, source, spec, pipe, plan =>
            {
                wanted = plan.Columns.Select(column => column.Source).ToList();
                progress.Start(work, new TableCopyStarted { EstimatedRows = source.Table.EstimatedRows, SkippedColumns = plan.Review.SkippedColumns });
            }, progress, answer), async over =>
            {
                if (!await progress.StartedAsync(over))
                {
                    return;
                }
                // Whatever ends the work, the source must not be read any more when this returns.
                using var reads = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var reading = pipe.FillAsync(source.ReadRows(wanted, reads.Token), over, reads.Token);
                try
                {
                    await progress.FollowAsync(over);
                }
                finally
                {
                    await reads.CancelAsync();
                    await reading;
                }
            }, Timeout, SqliteTableCopier.NoFreePlace, ct);
        }

        // ---- On the work's thread ----

        private void Copy(SqliteWork work, ITableTransferSource source, TableCopySpec spec, SqliteRowPipe pipe, Action<SqliteTransferPlan> onPlanned, SqliteCopyProgress progress,
            Action<TableCopyResult> answer)
        {
            var plan = Checked(Plan(work, source.Table, spec, null));
            onPlanned(plan);
            // A source that has to sort first, or waits for somebody else's lock, takes its time before the first row. The file isn't locked yet.
            pipe.WaitForFirst(work);

            using var fill = new SqliteTableFill(work) { SavePatience = SavePatience ?? SqliteTableFill.UsualSavePatience };
            fill.Begin();
            // Again, now that nobody can change the file any more. The rows on their way are for the columns of the first plan.
            var now = Checked(Plan(work, source.Table, spec, null));
            if (!now.Columns.Select(column => column.Target).SequenceEqual(plan.Columns.Select(column => column.Target)))
            {
                throw new InvalidScriptException(TargetChanged);
            }
            var orAbort = false;
            if (spec.Mode == TableCopyMode.Append)
            {
                orAbort = SqliteEditTable.Read(work, spec.TargetSchema, spec.TargetTable).HasConflictRule;
                fill.WaitWithForeignKeysToItself(spec.TargetTable);
            }
            else
            {
                fill.Create(plan.Review.CreateTable!);
            }

            var columns = plan.Columns;
            var sources = columns.Select(column => column.Source).ToList();
            fill.OpenRows(spec.TargetTable, columns.Select(column => column.Target.Name).ToList(), orAbort);
            foreach (var row in pipe.Read(work, Patience, SourceIsSilent, eachWait: true))
            {
                var values = new SqliteValue?[row.Length];
                for (var i = 0; i < values.Length; i++)
                {
                    (values[i], var problem) = columns[i].Read(row[i]);
                    if (problem is not null)
                    {
                        throw new TransferValueException(source.Table, sources, row, fill.Rows + 1, i, problem);
                    }
                }
                SqliteTableCopier.Add(fill, values);
                progress.Report(fill.Rows);
            }
            answer(new TableCopyResult { RowsCopied = fill.Rows, SkippedColumns = plan.Review.SkippedColumns, Notes = plan.Review.Notes(source.RowRemarks) });
            SqliteTableCopier.Save(fill);
        }

        private static SqliteTransferPlan Checked(SqliteTransferPlan plan) => plan.Review.Blocker is { } blocker ? throw new InvalidScriptException(blocker) : plan;

        private static SqliteTransferPlan Plan(SqliteWork work, SharedTable table, TableCopySpec spec, string? fileProblem)
        {
            SqliteIdentifier.QuoteInput(spec.TargetTable, nameof(spec.TargetTable));
            return spec.Mode == TableCopyMode.Append
                ? SqliteTransferSql.Append(table, SqliteEditTable.Read(work, spec.TargetSchema, spec.TargetTable), SqliteTableCopier.HasTriggers(work, spec.TargetTable), fileProblem)
                : SqliteTransferSql.Create(table, spec.TargetSchema, spec.TargetTable, fileProblem, createTable => SqliteTableFill.WhyNot(work, createTable, out _));
        }
    }
}

using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using SQLitePCL;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // Copies a table to another table of the same file or of another one. One SqliteWork does all of it: it writes the target, and reads the source on the same
    // thread, a row at a time. Attaching the other file, SQLite's own way, is forbidden (SqliteFileConnection). The new table and its rows are one transaction.
    internal sealed class SqliteTableCopier : ITableCopier
    {
        internal static readonly string NoFreePlace = string.Create(CultureInfo.InvariantCulture,
            $"The copy waited {SqliteTableEditor.UsualTimeout.TotalSeconds:0} seconds for a free place: other SQLite queries on this server had to end first. Try again in a moment.");

        internal const string SourceChanged = "Another program changed the source file while the copy was reading it, so the rows can't be trusted. Nothing was copied. Try again.";

        private readonly SqliteFolder _folder;
        private readonly SqliteWorkPlaces _places;
        private readonly string? _database;

        // database: null for a client without one (the connect test), which copies nothing.
        public SqliteTableCopier(SqliteFolder folder, SqliteWorkPlaces places, string? database)
        {
            _folder = folder;
            _places = places;
            _database = database;
        }

        // Others only in a test.
        internal TimeSpan Timeout { get; init; } = SqliteTableEditor.UsualTimeout;
        internal TimeSpan? SavePatience { get; init; }

        public async Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec, Func<TableCopyStarted, Task> onStarted,
            Func<long, Task> onProgress, CancellationToken ct = default)
        {
            if (!_places.Options.AllowWrites)
            {
                throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.CopyTable);
            }
            if (source is not SqliteClient { DatabaseName: { } sourceDatabase })
            {
                throw new InvalidScriptException("Only a table of another SQLite file can be copied like this.");
            }
            var database = _database ?? throw new InvalidOperationException("A SQLite copy needs a database.");
            SqliteIdentifier.QuoteInput(spec.TargetTable, nameof(spec.TargetTable));
            if (spec.TargetSchema != SqliteSchemaReader.MainSchema)
            {
                throw new InvalidScriptException("A SQLite file has one schema: main.");
            }
            ct.ThrowIfCancellationRequested();

            var progress = new SqliteCopyProgress(onStarted, onProgress);
            return await SqliteFillingRun.RunAsync(_places, _folder, database, (SqliteWork work, Action<TableCopyResult> answer) => Copy(work, sourceDatabase, database, spec, progress, answer), async over =>
            {
                if (await progress.StartedAsync(over))
                {
                    await progress.FollowAsync(over);
                }
            }, Timeout, NoFreePlace, ct);
        }

        // On the work's thread.
        private void Copy(SqliteWork work, string sourceDatabase, string database, TableCopySpec spec, SqliteCopyProgress progress, Action<TableCopyResult> answer)
        {
            using var fill = new SqliteTableFill(work) { SavePatience = SavePatience ?? SqliteTableFill.UsualSavePatience };
            fill.Begin();
            TableCopyResult result = null!;
            // Within one file one connection does both, and what is written needn't wait in memory for a reader. But a trigger of the target could change
            // the source's rows while they are read. A second connection doesn't see that.
            if (sourceDatabase == database && !(spec.Mode == TableCopyMode.Append && HasTriggers(work, spec.TargetTable)))
            {
                result = CopyRows(work, work, fill, spec, isSameFile: true, progress);
            }
            else
            {
                // Closed before the end: whoever waits for the source file, another copy the other way round too, can go on.
                work.AlsoRead(_folder, sourceDatabase, source =>
                {
                    source.Execute("BEGIN");
                    result = CopyRows(source, work, fill, spec, sourceDatabase == database, progress);
                    if (source.ReadWithoutLock is { HasChanged: true })
                    {
                        throw new InvalidScriptException(SourceChanged);
                    }
                });
            }
            answer(result);
            Save(fill);
        }

        internal static bool HasTriggers(SqliteWork work, string table)
            => SqliteEditTable.Rows(work, "SELECT 1 FROM sqlite_schema WHERE type = 'trigger' AND tbl_name = ?1 COLLATE NOCASE LIMIT 1", table).Count > 0;

        private static TableCopyResult CopyRows(SqliteWork source, SqliteWork target, SqliteTableFill fill, TableCopySpec spec, bool isSameFile, SqliteCopyProgress progress)
        {
            var from = SqliteEditTable.Read(source, spec.SourceSchema, spec.SourceTable);
            if (from.ReadOnlyReason == SqliteEditTable.VirtualTable)
            {
                throw new InvalidScriptException(VirtualSource(from));
            }

            List<SqliteCopyColumn> columns;
            List<string> skipped = [], notes = [];
            var orAbort = from.HasConflictRule;
            if (spec.Mode == TableCopyMode.Append)
            {
                if (isSameFile && SqliteTableImportSql.Folded(spec.SourceTable) == SqliteTableImportSql.Folded(spec.TargetTable))
                {
                    throw new InvalidScriptException("A table can't be copied into itself.");
                }
                var into = SqliteEditTable.Read(target, spec.TargetSchema, spec.TargetTable);
                (columns, skipped, notes) = SqliteTableCopySql.ExistingColumns(from, into);
                orAbort = into.HasConflictRule;
                fill.WaitWithForeignKeysToItself(spec.TargetTable);
            }
            else
            {
                var createTable = SqliteTableCopySql.CreateTable(from, spec.TargetTable);
                if (SqliteTableFill.WhyNot(target, createTable, out var error) is { } problem)
                {
                    // A CHECK can name its own table: t1.a > 0. Only the name after CREATE TABLE is another one.
                    throw new InvalidScriptException(error!.Message.StartsWith("no such column", StringComparison.Ordinal) ? $"{problem} {SqliteTableCopySql.UseAScript}" : problem, error);
                }
                fill.Create(createTable);
                if (!SqliteTableCopySql.IsSame(source, spec.SourceTable, target, spec.TargetTable))
                {
                    throw new InvalidScriptException(SqliteTableCopySql.NotUnderstood);
                }
                columns = SqliteTableCopySql.NewColumns(from, SqliteEditTable.IsUtf8(target));
            }

            progress.Start(target, new TableCopyStarted { EstimatedRows = CountRows(source, from), SkippedColumns = skipped });
            fill.OpenRows(spec.TargetTable, columns.Select(column => column.Target.Name).ToList(), orAbort);
            var becameText = new bool[columns.Count];
            foreach (var row in SqliteTableRows.Read(source, spec.SourceTable, columns.Select(column => column.Source.Name).ToList(), asTexts: false))
            {
                for (var i = 0; i < row.Length; i++)
                {
                    (row[i], var problem) = SqliteTableCopySql.Keep(columns[i].Target, row[i], ref becameText[i]);
                    if (problem is not null)
                    {
                        throw new InvalidScriptException(SqliteTableCopySql.Problem(fill.Rows + 1, columns[i], problem));
                    }
                }
                Add(fill, row);
                progress.Report(fill.Rows);
            }
            var texts = columns.Where((_, i) => becameText[i]).Select(column => SqliteIdentifier.Quote(column.Target.Name)).ToList();
            if (texts.Count > 0)
            {
                notes.Add($"Numbers became texts in these columns of the target, which are for texts: {string.Join(", ", texts)}.");
            }
            return new TableCopyResult { RowsCopied = fill.Rows, SkippedColumns = skipped, Notes = notes };
        }

        // An error about the row says which one. SQLite's words can quote a value, so they are never logged: the exception's cause is one of the database's (LoggedError).
        internal static void Add(SqliteTableFill fill, SqliteValue?[] row)
        {
            try
            {
                fill.Add(row);
            }
            catch (SqliteFileException ex) when (SqliteTableFill.IsAboutTheRow(ex))
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture, $"Row {fill.Rows}: {new SqliteErrorDescriber(allowWrites: true).Describe(ex)}"), ex);
            }
        }

        internal static void Save(SqliteTableFill fill)
        {
            try
            {
                fill.Save();
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_CONSTRAINT)
            {
                throw new InvalidScriptException($"{new SqliteErrorDescriber(allowWrites: true).Describe(ex)}. The table checks this only when all rows are in, so the row isn't known.", ex);
            }
        }

        internal static string VirtualSource(SqliteEditTable table) => $"{table.Name} is a virtual table: SQLite's module for it keeps the rows, so it can't be copied.";

        // For the progress. A huge table isn't counted to its end. Null: not known.
        internal static long? CountRows(SqliteWork work, SqliteEditTable table)
        {
            long? count = null;
            work.TryWithin(TimeSpan.FromSeconds(1), () =>
            {
                using var prepared = work.Prepare(Encoding.UTF8.GetBytes($"SELECT count(*) FROM {table.Quoted}"), 0, out _);
                work.Must(raw.sqlite3_step(prepared));
                count = raw.sqlite3_column_int64(prepared, 0);
            });
            return count;
        }
    }
}

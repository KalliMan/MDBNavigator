using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;

namespace MDBNavigator.Providers.Sqlite
{
    // Reads a table of a file for a copy to another database type. Like every read of rows on a thread of its own (SqliteWork), with one of the places.
    internal sealed class SqliteTransferReader : ITableTransferReader
    {
        // A column can hold values that its type doesn't promise, so the review looks at them, for as long as this.
        internal static readonly TimeSpan UsualLook = TimeSpan.FromSeconds(2);

        private readonly SqliteFolder _folder;
        private readonly SqliteWorkPlaces _places;
        private readonly string? _database;

        // database: null for a client without one (the connect test), which copies nothing.
        public SqliteTransferReader(SqliteFolder folder, SqliteWorkPlaces places, string? database)
        {
            _folder = folder;
            _places = places;
            _database = database;
        }

        // Others only in a test.
        internal TimeSpan Look { get; init; } = UsualLook;
        internal TimeSpan Timeout { get; init; } = SqliteTableEditor.UsualTimeout;

        private string Database => _database ?? throw new InvalidOperationException("A copy from SQLite needs a database.");

        public async Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default)
        {
            try
            {
                return await SqliteWork.RunAsync(_places, _folder, Database, write: false, work =>
                {
                    var (info, columns) = Read(work, schema, table);
                    return Looked(work, info, columns);
                }, Timeout, ct);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException(SqliteTableCopier.NoFreePlace, ex);
            }
        }

        public async Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default)
            => await SqliteTransferSource.OpenAsync(_places, _folder, Database, schema, table, Timeout, ct);

        // ---- On the work's thread ----

        internal static (SqliteEditTable Info, List<SqliteSourceColumn> Columns) Read(SqliteWork work, string schema, string table)
        {
            var info = SqliteEditTable.Read(work, schema, table);
            return info.ReadOnlyReason == SqliteEditTable.VirtualTable ? throw new InvalidScriptException(SqliteTableCopier.VirtualSource(info))
                : (info, info.Columns.Select(column => new SqliteSourceColumn(column, info.IsStrict)).ToList());
        }

        internal static SharedTable Describe(SqliteEditTable info, IReadOnlyList<SharedColumn> columns, long? rows, IReadOnlyList<TransferRemark> remarks) => new()
        {
            Schema = SqliteSchemaReader.MainSchema, Name = info.Name, Columns = columns, EstimatedRows = rows, Remarks = remarks
        };

        // What the declared types say, corrected by what the rows have.
        private SharedTable Looked(SqliteWork work, SqliteEditTable info, List<SqliteSourceColumn> columns)
        {
            var count = SqliteTableCopier.CountRows(work, info);
            var misfits = new string?[columns.Count];
            var nulls = new long?[columns.Count];
            var rows = 0L;
            var sawAll = work.TryWithin(Look, () =>
            {
                foreach (var row in SqliteTableRows.Read(work, info.Name, info.Columns.Select(column => column.Name).ToList(), asTexts: true))
                {
                    rows++;
                    for (var i = 0; i < row.Length; i++)
                    {
                        misfits[i] ??= columns[i].Read(row[i]).Problem is { } problem ? string.Create(CultureInfo.InvariantCulture, $"Row {rows} has a value that stops the copy: {problem}.") : null;
                        if (row[i] is null && columns[i].Shared.KeyPosition is not null)
                        {
                            nulls[i] ??= rows;
                        }
                    }
                }
            });
            var canStop = columns.Any(column => column.Shared.StopsIf is not null);
            return Describe(info, columns.Select((column, i) => With(column.Shared, misfits[i], nulls[i], sawAll)).ToList(), count,
                sawAll || !canStop ? [] : [new TransferRemark(TransferRemarkWeight.Fact, string.Create(CultureInfo.InvariantCulture, $"Only the first {rows:N0} rows were looked at. A value in a later one can still stop the copy."))]);
        }

        // sawAll: every value was read, so one without a problem won't stop the copy, unless somebody changes the table until then.
        // nullRow: the first one that has no value in a column of the key. Whether that stops the copy is for the writing half to say.
        private static SharedColumn With(SharedColumn column, string? misfit, long? nullRow, bool sawAll) => new()
        {
            Name = column.Name, Type = column.Type, SourceType = column.SourceType, IsNullable = column.IsNullable, KeyPosition = column.KeyPosition, IsNumbered = column.IsNumbered,
            IsAsText = column.IsAsText, StopsIf = sawAll || misfit is not null ? null : column.StopsIf,
            Remarks =
            [
                .. column.Remarks,
                .. nullRow is null ? [] : new[] { new TransferRemark(TransferRemarkWeight.Fact, string.Create(CultureInfo.InvariantCulture, $"Row {nullRow} is NULL here, in a column of the primary key. SQLite allows that; other databases don't.")) },
                .. misfit is null ? [] : new[] { new TransferRemark(TransferRemarkWeight.Blocks, misfit) }
            ]
        };
    }
}

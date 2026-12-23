namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // What a copy would do, before it writes anything. The copy itself works it out again and never takes one from outside.
    // Made only by Of (the constructor is private).
    public sealed class TransferReview
    {
        private TransferReview(IReadOnlyList<TransferColumnReview> columns, IReadOnlyList<TransferRemark> remarks, string? createTable)
        {
            Columns = columns;
            Remarks = remarks;
            CreateTable = createTable;
        }

        // One for each column of the source, in its order, and after them those that are left out.
        public IReadOnlyList<TransferColumnReview> Columns { get; }
        // About the table: the source's first.
        public IReadOnlyList<TransferRemark> Remarks { get; }
        // The statement that makes the table, the primary key included; also when something blocks the copy, so that the user can
        // change it and run it by hand. Null for an existing table.
        public string? CreateTable { get; }

        // Why the copy can't be done: the first remark that blocks it, the table's before the columns'. Null: it can.
        public string? Blocker
            => Remarks.Where(Blocks).Select(remark => remark.Text)
                .Concat(Columns.SelectMany(column => column.Remarks.Where(Blocks).Select(remark => OfColumn(column, remark))))
                .FirstOrDefault();

        // For TableCopyStarted and TableCopyResult.
        public IReadOnlyList<string> SkippedColumns => Columns.Where(column => column.IsSkipped).Select(column => column.Name).ToList();

        // For TableCopyResult.Notes: every remark but those of skipped columns, which have their own list. more: what only the rows
        // could tell (ITableTransferSource.RowRemarks, and the target's own).
        public IReadOnlyList<string> Notes(params IEnumerable<TransferRemark> more)
            => Remarks.Select(remark => remark.Text)
                .Concat(Columns.Where(column => !column.IsSkipped)
                    .SelectMany(column => column.Remarks.Select(remark => OfColumn(column, remark))))
                .Concat(more.Select(remark => remark.Text))
                .ToList();

        // columns: one for each of source.Columns, in that order, or ArgumentException: a column that nobody speaks of would be
        // a silent difference. createTable: always in create mode, null in append mode.
        // Adds the columns that are left out; for a new table, a remark (Loss) when that costs it the primary key; and a remark that
        // blocks the copy when no column gets values.
        public static TransferReview Of(SharedTable source, IReadOnlyList<TransferColumnReview> columns,
            IEnumerable<TransferRemark> remarks, string? createTable)
        {
            if (!columns.Select(column => column.Name).SequenceEqual(source.Columns.Select(column => column.Name), StringComparer.Ordinal))
            {
                throw new ArgumentException("There must be one review for each column of the source, in its order.", nameof(columns));
            }

            var allColumns = columns.Concat(source.LeftOut.Select(TransferColumnReview.LeftOut)).ToList();
            var allRemarks = new List<TransferRemark>(source.Remarks);
            if (createTable is not null && source.LeftOut.FirstOrDefault(column => column.IsInKey) is { } lost)
            {
                allRemarks.Add(new TransferRemark(TransferRemarkWeight.Loss,
                    $"The new table gets no primary key: column {lost.Name} of the key isn't copied."));
            }
            if (allColumns.All(column => column.TargetName is null))
            {
                allRemarks.Add(new TransferRemark(TransferRemarkWeight.Blocks, "No column of the table can be copied."));
            }
            allRemarks.AddRange(remarks);
            return new TransferReview(allColumns, allRemarks, createTable);
        }

        private static bool Blocks(TransferRemark remark) => remark.Weight == TransferRemarkWeight.Blocks;

        // A column's remark outside its row has to say which column it is about.
        private static string OfColumn(TransferColumnReview column, TransferRemark remark) => $"Column {column.Name}: {remark.Text}";
    }
}

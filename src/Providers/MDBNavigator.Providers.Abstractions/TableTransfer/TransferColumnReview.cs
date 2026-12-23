namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // What becomes of one column of the source. Made by Of, Skipped and NotWritten (the constructor is private), which add what is
    // the same for every target.
    public sealed class TransferColumnReview
    {
        private TransferColumnReview(string name, string sourceType, string? targetName, string? targetType,
            IReadOnlyList<TransferRemark> remarks, string? stopsIf, bool isSkipped)
        {
            Name = name;
            SourceType = sourceType;
            TargetName = targetName;
            TargetType = targetType;
            Remarks = remarks;
            StopsIf = stopsIf;
            IsSkipped = isSkipped;
        }

        public string Name { get; }
        public string SourceType { get; }
        // The column that gets the values, and its type as the target names it. Both null when the column isn't copied.
        public string? TargetName { get; }
        public string? TargetType { get; }
        public IReadOnlyList<TransferRemark> Remarks { get; }
        // When a value would stop the copy, as a clause that ends "The copy stops if ", without a full stop: "a number is beyond int".
        // The source's clause and the target's, with ", or if " between them when there are both. Null: no value of the source's type can.
        public string? StopsIf { get; }
        // An existing table has no column of its name (TableCopyResult.SkippedColumns). Not for a column that is left out or not written.
        public bool IsSkipped { get; }

        // remarks: the target's own. The source's come first, then "Copied as text." (Fact) for IsAsText, then these.
        public static TransferColumnReview Of(SharedColumn column, string targetName, string targetType,
            IEnumerable<TransferRemark> remarks, string? stopsIf = null)
        {
            var all = new List<TransferRemark>(column.Remarks);
            if (column.IsAsText)
            {
                all.Add(new TransferRemark(TransferRemarkWeight.Fact, "Copied as text."));
            }
            all.AddRange(remarks);
            var stops = column.StopsIf is { } source && stopsIf is not null ? $"{source}, or if {stopsIf}" : column.StopsIf ?? stopsIf;
            return new TransferColumnReview(column.Name, column.SourceType, targetName, targetType, all, stops, false);
        }

        // Append only: the target has no column of that name. The source's remarks and its StopsIf are left out: nothing of the
        // column travels. One remark (Loss): "Not copied: the target has no column of that name."
        public static TransferColumnReview Skipped(SharedColumn column)
            => NotCopied(column.Name, column.SourceType, "the target has no column of that name", true);

        // Append only: the target has the column, but its values can't come from outside (computed, generated, rowversion). As Skipped,
        // with the remark "Not copied: {reason}." and IsSkipped false. reason: a clause without a full stop.
        public static TransferColumnReview NotWritten(SharedColumn column, string reason)
            => NotCopied(column.Name, column.SourceType, reason, false);

        // One remark (Loss): "Not copied: {Reason}."
        internal static TransferColumnReview LeftOut(LeftOutColumn column)
            => NotCopied(column.Name, column.SourceType, column.Reason, false);

        private static TransferColumnReview NotCopied(string name, string sourceType, string reason, bool isSkipped)
            => new(name, sourceType, null, null, [new TransferRemark(TransferRemarkWeight.Loss, $"Not copied: {reason}.")], null, isSkipped);
    }
}

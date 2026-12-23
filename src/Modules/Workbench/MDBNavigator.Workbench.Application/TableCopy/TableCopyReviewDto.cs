namespace MDBNavigator.Workbench.Application.TableCopy
{
    // What a copy to another database type would do. Nothing is written, and the copy doesn't take it back: it works everything out
    // again. All texts are whole sentences, so that the dialog, the script and a demo guest's view say the same.
    public class TableCopyReviewDto
    {
        // One for each column of the source, those that aren't copied included.
        public required IReadOnlyList<TableCopyReviewColumnDto> Columns { get; init; }
        // About the whole table.
        public required IReadOnlyList<TableCopyRemarkDto> Remarks { get; init; }
        // What no new table gets, whatever the source has. Null for an existing table.
        public string? NotInNewTable { get; init; }
        // Why the copy can't start: the first of the remarks that block it, with its column's name in front. Null: it can.
        public string? Blocker { get; init; }
        // The CREATE TABLE statement, with the remarks as comments; also when something blocks the copy, so that the user can change
        // it and run it by hand. Null for an existing table, and when no column can be copied.
        public string? Script { get; init; }
    }

    public class TableCopyReviewColumnDto
    {
        public required string Name { get; init; }
        public required string SourceType { get; init; }
        // Both null when the column isn't copied; a remark says why. An existing column's name can differ in case.
        public string? TargetName { get; init; }
        public string? TargetType { get; init; }
        public required IReadOnlyList<TableCopyRemarkDto> Remarks { get; init; }
        // Which values would stop the copy. Null: none can.
        public string? CanStop { get; init; }
    }

    public class TableCopyRemarkDto
    {
        // The TransferRemarkWeight name: Fact, Loss (the user accepts it with Copy) or Blocks.
        public required string Weight { get; init; }
        public required string Text { get; init; }
    }
}

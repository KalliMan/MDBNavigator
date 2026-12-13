namespace MDBNavigator.Workbench.Application.TableData
{
    public static class TableDataLimits
    {
        // Keep in sync with mdb-navigator-ui/src/models/tableData/tableDataLimits.ts.
        // Rows loaded into the Edit Data tab.
        public const int MaxRows = 1000;
        // Changes in one review or apply.
        public const int MaxChanges = 1000;
        // A longer value is cut when loaded (and its cell can't be edited).
        public const int MaxValueChars = 10_000;
        // The optional WHERE condition's text.
        public const int MaxFilterLength = 4000;
    }
}

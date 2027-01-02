namespace MDBNavigator.Workbench.Application.CsvImport
{
    public static class CsvImportLimits
    {
        // Keep in sync with mdb-navigator-ui/src/models/csvImport/csvImportLimits.ts (MaxFileBytes, SampleBytes, MaxColumns, NameMaxLength).

        // A whole file, for import.
        public const int MaxFileBytes = 100 * 1024 * 1024;

        // The start of a file, for preview and script.
        public const int SampleBytes = 1024 * 1024;

        // PostgreSQL's limit for one table, the largest one; the other providers check their own (SQL Server 1,024, MySQL and MariaDB 1,017, Oracle 1,000). SQLite takes 2,000.
        public const int MaxColumns = 1600;

        // Table and column names: SQL Server's limit, the largest one, and SQLite's here, which has none of its own; the other
        // providers check their own (PostgreSQL 63 bytes, MySQL and MariaDB 64 characters, Oracle 128 bytes).
        public const int NameMaxLength = 128;

        // One row's text. More is an error: it is usually a quote that never ends, which would otherwise swallow the file.
        public const int MaxRecordChars = 1024 * 1024;

        // Rows the preview returns.
        public const int MaxPreviewRows = 100;

        // A preview value or sample is cut to this many characters.
        public const int PreviewValueChars = 200;

        // Rows written into the script.
        public const int MaxScriptRows = 1000;

        // The options part of an upload, in bytes.
        public const int MaxOptionsBytes = 512 * 1024;
    }
}

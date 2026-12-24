// Limits of the Import CSV dialog.
// Keep in sync with src/Modules/Workbench/MDBNavigator.Workbench.Application/CsvImport/CsvImportLimits.cs.
export const MAX_FILE_BYTES = 100 * 1024 * 1024;
export const SAMPLE_BYTES = 1024 * 1024;
export const MAX_COLUMNS = 1600;
// PostgreSQL's. The server's own number is 128, SQL Server's and SQLite's, which the UI has in their dialects (sqlDialect.ts).
export const NAME_MAX_LENGTH = 63;

// Limit of the Copy Table dialog: PostgreSQL's. Another server type has its own in models/connect/sqlDialect.ts.
// Keep both in sync with src/Modules/Workbench/MDBNavigator.Workbench.Application/TableCopy/TableCopyLimits.cs (NameMaxLengthOf).
export const TABLE_NAME_MAX_LENGTH = 63;

// Tables of one Copy Tables. Keep in sync with MaxTablesPerBatch in the same file.
export const MAX_TABLES_PER_BATCH = 200;

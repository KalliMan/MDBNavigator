// What POST /api/tableCopy takes and what the hub sends about a copy (camelCase JSON of the Workbench DTOs).

// Create: make the target table (it must not exist) and copy the rows. Append: add the rows to an existing table,
// matching columns by name.
export type TableCopyMode = 'Create' | 'Append';

// A table on a connected server: where the dialog starts from.
export interface TableRef {
  connectionId: string;
  databaseName: string;
  schema: string;
  table: string;
}

// Which table goes where: the body of POST /api/tableCopy/review, and without the id that of POST /api/tableCopy.
export interface TableCopyRequest {
  sourceConnectionId: string;
  sourceDatabase: string;
  sourceSchema: string;
  sourceTable: string;
  targetConnectionId: string;
  targetDatabase: string;
  targetSchema: string;
  targetTable: string;
  mode: TableCopyMode;
}

export interface StartTableCopyRequest extends TableCopyRequest {
  // Generated here; the hub messages name the copy by it, so the dialog listens before it posts.
  copyId: string;
}

// How much a remark matters: a plain fact, a loss the user accepts with Copy, or a reason why the copy can't start.
// Keep in sync with src/Providers/MDBNavigator.Providers.Abstractions/TableTransfer/TransferRemarkWeight.cs.
export type TableCopyRemarkWeight = 'Fact' | 'Loss' | 'Blocks';

export interface TableCopyRemark {
  weight: TableCopyRemarkWeight;
  // A whole sentence, as every text of the review.
  text: string;
}

export interface TableCopyReviewColumn {
  name: string;
  sourceType: string;
  // Both null when the column isn't copied; a remark says why. An existing column's name can differ in case.
  targetName: string | null;
  targetType: string | null;
  remarks: TableCopyRemark[];
  // Which values would stop the copy; null when none can.
  canStop: string | null;
}

// What a copy to another database type would do (the answer of POST /api/tableCopy/review). Nothing is written, and it is
// never sent back: the copy works it out again.
export interface TableCopyReview {
  // One for each column of the source, those that aren't copied included.
  columns: TableCopyReviewColumn[];
  // About the whole table.
  remarks: TableCopyRemark[];
  // What no new table gets; null for an existing table.
  notInNewTable: string | null;
  // Why the copy can't start: the first remark that blocks it, a column's with "Column x: " in front. null: it can.
  blocker: string | null;
  // The CREATE TABLE statement with the remarks as comments; null for an existing table, and when no column can be copied.
  script: string | null;
}

// Once when the rows start (rowsCopied 0), then at most every 500 ms.
export interface TableCopyProgress {
  copyId: string;
  rowsCopied: number;
  // The source's row estimate from the catalog; null when unknown (never analyzed, or a partitioned table).
  estimatedRows: number | null;
  elapsedMs: number;
}

// Exactly once, last. On Failed and Cancelled nothing was written to the target, except with errorCode 'OutcomeUnknown'.
export interface TableCopyFinished {
  copyId: string;
  status: 'Completed' | 'Failed' | 'Cancelled';
  rowsCopied: number;
  elapsedMs: number;
  // Append mode, Completed only: source columns the target has no column of that name for.
  skippedColumns: string[];
  // Completed only: sentences about what is different in the target, or not sure. Empty for a copy within
  // PostgreSQL. Between two database types the remarks of the copy's own review.
  notes?: string[];
  error: string | null;
  // 'NotConnected' when a server no longer has the connection; 'OutcomeUnknown' when the copy failed but rows may have
  // stayed in the target (error says what to look at); otherwise null.
  errorCode: string | null;
}

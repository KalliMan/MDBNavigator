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

export interface StartTableCopyRequest {
  // Generated here; the hub messages name the copy by it, so the dialog listens before it posts.
  copyId: string;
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
  // Completed only: sentences about what is different in the target, or not sure. Empty for PostgreSQL.
  notes?: string[];
  error: string | null;
  // 'NotConnected' when a server no longer has the connection; 'OutcomeUnknown' when the copy failed but rows may have
  // stayed in the target (error says what to look at); otherwise null.
  errorCode: string | null;
}

// What POST /api/tableCopy/batch takes and what the hub sends about a copy of several tables (camelCase JSON of
// TableCopyBatchDtos.cs).
import type { TableCopyFinished, TableCopyReview } from './tableCopy';

// Where the Copy Tables dialog starts from.
export interface CopyTablesSource {
  connectionId: string;
  databaseName: string;
}

// Into new tables, or into tables of the same names that are there: adding the rows, or deleting theirs first.
export type BatchCopyMode = 'Create' | 'Append' | 'Replace';

// What the server is busy with. Only Replace has the steps before the copying.
export type BatchStep = 'Copying' | 'Checking' | 'Emptying';

// What became of the rows that a Replace found in the tables.
export type BatchOldRows = 'Kept' | 'Deleted' | 'Unknown';

// Tables of one schema into tables of the same names: the body of POST /api/tableCopy/batch/review, and without the id
// that of POST /api/tableCopy/batch.
export interface TableCopyBatchRequest {
  sourceConnectionId: string;
  sourceDatabase: string;
  sourceSchema: string;
  targetConnectionId: string;
  targetDatabase: string;
  targetSchema: string;
  tables: string[];
  mode: BatchCopyMode;
}

export interface StartTableCopyBatchRequest extends TableCopyBatchRequest {
  // Generated here; the hub messages name the copy by it, so the dialog listens before it posts.
  copyId: string;
}

export type BatchTableStatus = 'Completed' | 'Failed' | 'Cancelled' | 'NotStarted';

// One table of a batch, when it is over or was never begun.
export interface BatchTableResult {
  table: string;
  // On Failed and Cancelled nothing of this table was written, except with errorCode 'OutcomeUnknown'.
  status: BatchTableStatus;
  rowsCopied: number;
  notes: string[];
  error: string | null;
  // As TableCopyFinished.errorCode.
  errorCode: string | null;
}

// Once when a table's rows start (rowsCopied 0), then at most every 500 ms.
export interface TableCopyBatchProgress {
  copyId: string;
  step: BatchStep;
  // The table being copied or checked: its place in the request's list. 0 while the old rows are deleted.
  index: number;
  rowsCopied: number;
  estimatedRows: number | null;
  // Of the whole batch.
  elapsedMs: number;
}

// Once for each table that was tried.
export interface TableCopyBatchTableFinished {
  copyId: string;
  index: number;
  table: BatchTableResult;
}

// Exactly once, last, with every table in the request's order.
export interface TableCopyBatchFinished {
  copyId: string;
  // Completed: every table. Cancelled: stopped before that. Failed: anything else.
  status: TableCopyFinished['status'];
  elapsedMs: number;
  tables: BatchTableResult[];
  // Why nothing was copied, when that is no single table's fault.
  error: string | null;
  // 'NotConnected', 'OutcomeUnknown' or null.
  errorCode: string | null;
  // null unless the mode is Replace.
  oldRows: BatchOldRows | null;
}

export interface BatchTableReview {
  table: string;
  // null when this table could not be reviewed; error says why.
  review: TableCopyReview | null;
  error: string | null;
}

// What POST /api/tableCopy/batch/check answers: why the rows of these tables can't be replaced, or null.
export interface TableReplaceCheck {
  refusal: string | null;
}

export interface TableCopyBatchReview {
  // The first tables of the request, in its order; fewer than were asked for when the server's time was over. Never empty.
  tables: BatchTableReview[];
}

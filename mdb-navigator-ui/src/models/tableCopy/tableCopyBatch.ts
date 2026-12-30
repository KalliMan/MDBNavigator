// What POST /api/tableCopy/batch takes and what the hub sends about a copy of several tables (camelCase JSON of
// TableCopyBatchDtos.cs).
import type { TableCopyFinished, TableCopyReview } from './tableCopy';

// Where the Copy Tables dialog starts from.
export interface CopyTablesSource {
  connectionId: string;
  databaseName: string;
}

// Tables of one schema into new tables of the same names: the body of POST /api/tableCopy/batch/review, and without the id
// that of POST /api/tableCopy/batch.
export interface TableCopyBatchRequest {
  sourceConnectionId: string;
  sourceDatabase: string;
  sourceSchema: string;
  targetConnectionId: string;
  targetDatabase: string;
  targetSchema: string;
  tables: string[];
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
  // The table being copied: its place in the request's list.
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
}

export interface BatchTableReview {
  table: string;
  // null when this table could not be reviewed; error says why.
  review: TableCopyReview | null;
  error: string | null;
}

export interface TableCopyBatchReview {
  // The first tables of the request, in its order; fewer than were asked for when the server's time was over. Never empty.
  tables: BatchTableReview[];
}

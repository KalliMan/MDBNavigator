export type CommandExecutionStatus = 'Completed' | 'Failed' | 'Cancelled';

// Sent by the server exactly once per streamed execution.
export interface CommandFinishedResult {
  executionId: string;
  status: CommandExecutionStatus;
  rowCount: number;
  recordsAffected: number;
  elapsedMs: number;
  // True when at least one result set stopped at the server's row limit.
  truncated: boolean;
  error?: string | null;
  // A failed run: the index in the sent script (UTF-16 units, as a JS string counts) of the place the database
  // reported; null or absent when it gave none.
  errorOffset?: number | null;
  // 'NotConnected' when the run could not start because the server no longer has the connection; otherwise null.
  errorCode?: string | null;
  // What the run may have changed in the tree, whether it ended well or not. Only MongoDB's provider says it; null or absent
  // when there is nothing.
  changedObjects?: ChangedObject[] | null;
}

// name: a collection or view of the run's database.
// List: it may be new, gone or renamed. Definition: its indexes may have changed. Contents: its documents may have, and it may be
// new, because MongoDB makes a missing collection at the first write (ChangedObject.cs).
export interface ChangedObject {
  name: string;
  change: 'List' | 'Definition' | 'Contents';
}

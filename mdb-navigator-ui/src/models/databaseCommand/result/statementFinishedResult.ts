// Sent by the server after each statement that ran to its end (SignalR "StatementFinished"). A failed statement has none.
export interface StatementFinishedResult {
  executionId: string;
  // Position in the script, from 0.
  statementIndex: number;
  // As in the statement's StatementStarted.
  line: number;
  // Where the statement starts in the text that ran: a 0-based index in UTF-16 units, as a JS string counts.
  offset: number;
  rowCount: number;
  // Result sets the statement sent: 0 for DDL or an update without RETURNING, 1 for a select (even with no rows).
  resultSetCount: number;
  // -1 when the statement changes no rows (a select).
  recordsAffected: number;
  elapsedMs: number;
}

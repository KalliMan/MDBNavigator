// Sent by the server before each statement of a run (SignalR "StatementStarted").
export interface StatementStartedResult {
  executionId: string;
  // Position in the script, from 0; the statementIndex of the statement's result sets.
  statementIndex: number;
  statementCount: number;
  line: number;
}

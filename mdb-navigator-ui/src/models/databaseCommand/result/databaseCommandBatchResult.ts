import { CellValue } from "./cellValue";
import { DatabaseCommandResultField } from "./databaseCommandResultField";

// One batch of a streamed result set (SignalR "BatchCommandResult").
export interface DatabaseCommandBatchResult {
  // "{executionId}_{resultSetIndex}"
  id: string;
  executionId: string;
  index: number;
  resultSetIndex: number;
  // The statement the result set belongs to (StatementStarted's statementIndex). resultSetIndex counts the run's
  // result sets from 0 without gaps; a statement can have none or, on some servers, several.
  statementIndex: number;
  isFirstBatch: boolean;
  isLastBatch: boolean;
  fields?: DatabaseCommandResultField[];
  rows: CellValue[][];
  // Last batch only: the result set stopped at the server's row limit.
  truncated: boolean;
  // Last batch only: the server is still reading the statement's remaining rows away.
  skippingRest: boolean;
}

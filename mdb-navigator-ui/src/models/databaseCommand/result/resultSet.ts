import { CellValue } from "./cellValue";
import { DatabaseCommandResultField } from "./databaseCommandResultField";

// One result set of an execution, with its rows parsed once as they stream in.
export interface ResultSet {
  id: string;
  resultSetIndex: number;
  // The statement it belongs to.
  statementIndex: number;
  fields: DatabaseCommandResultField[];
  rows: CellValue[][];
  isComplete: boolean;
  // Stopped at the server's row limit.
  truncated: boolean;
  // The server is still reading the statement's remaining rows away.
  skippingRest: boolean;
}

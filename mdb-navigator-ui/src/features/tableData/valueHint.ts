import { ServerType } from '../../types/serverTypeOptions';

// How the tab writes a value whose kind its column doesn't tell, for the line under the grid; null where every column tells. The server's side is
// SqliteEditValue.cs.
export function valueHint(serverType: ServerType | null): string | null {
  return serverType === ServerType.SQLite
    ? "Values: x'00FF' is a blob. In a column without a type, 5 is a number and '5', in quotes, a text."
    : null;
}

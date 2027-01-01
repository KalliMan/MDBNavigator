import { ServerType } from '../../types/serverTypeOptions';

// What the grid itself doesn't tell about a value, for the line under it; null where there is nothing to say. SQLite: how the tab writes a value whose kind
// its column doesn't tell (the server's side is SqliteEditValue.cs). Oracle: emptyTextIsNull in sqlDialect.ts.
export function valueHint(serverType: ServerType | null): string | null {
  switch (serverType) {
    case ServerType.SQLite:
      return "Values: x'00FF' is a blob. In a column without a type, 5 is a number and '5', in quotes, a text.";
    case ServerType.Oracle:
      return 'To Oracle an empty text is NULL, so one that is typed is saved as NULL.';
    default:
      return null;
  }
}

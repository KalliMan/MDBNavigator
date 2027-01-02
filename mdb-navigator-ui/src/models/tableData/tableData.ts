// What POST /api/tableData/... takes and returns (camelCase JSON of the Workbench DTOs). Every value is a text: PostgreSQL's
// own for it, or the one the result grid shows for MS SQL Server, MySQL, MariaDB and Oracle (there a float has all its digits and a
// timestamp is in UTC). For SQLite it also tells a value's own type where the column doesn't (valueHint.ts). So bigints,
// numerics, timestamps and JSON never pass through a JavaScript number or date.
import type { DbTypeCategory } from '../databaseCommand/result/dbTypeCategory';

// Why a column can't be edited: the server computes it (Generated), numbers it (Identity: GENERATED ALWAYS, or any
// identity column of MS SQL Server), or it is binary data (Binary). The type can't be written back from its text
// (Unsupported: MS SQL Server, MySQL and Oracle). Only MS SQL Server's: what is shown isn't the value, because it is encrypted or
// masked for this login (Hidden).
export type ColumnReadOnlyReason = 'Generated' | 'Identity' | 'Binary' | 'Hidden' | 'Unsupported';

export interface TableDataColumn {
  name: string;
  // With its modifier, for display: "character varying(50)".
  dataTypeName: string;
  category: DbTypeCategory;
  isNullable: boolean;
  // 1-based position in the primary key; null when the column is not part of it.
  keyPosition: number | null;
  // A DEFAULT, an identity or a generated column: leaving it out of an insert does not make it NULL.
  hasDefault: boolean;
  readOnly: ColumnReadOnlyReason | null;
}

export interface TableDataRow {
  // One per column: the value's text form; null is SQL NULL. A cut value holds its first characters only.
  values: (string | null)[];
  // Indexes of the values that were cut for size; null when none was.
  cut: number[] | null;
}

export interface TableData {
  connectionId: string;
  dataSource: string;
  databaseName: string;
  schema: string;
  table: string;
  columns: TableDataColumn[];
  // False: the rows can't be changed. Then readOnlyReason says why; without one the table has no primary key.
  hasPrimaryKey: boolean;
  readOnlyReason?: string | null;
  rows: TableDataRow[];
  // More rows match than were returned.
  hasMore: boolean;
}

export type TableChangeKind = 'Insert' | 'Update' | 'Delete';

export interface CellChange {
  column: string;
  // The new value's text; null is SQL NULL.
  value: string | null;
  // Update only: the value as it was loaded, so the server can tell that someone else changed the cell since.
  original: string | null;
}

export interface TableChange {
  kind: TableChangeKind;
  // Update and delete: the primary key's values as loaded, in key order. Null for an insert.
  key: string[] | null;
  cells: CellChange[];
}

export interface ApplyResult {
  applied: boolean;
  rowsAffected: number;
  // Index in the list as it was sent; null when applied, and when the commit itself failed (a deferred constraint).
  failedChange: number | null;
  error: string | null;
  // Not applied, but the changes, or some of them, may have been saved all the same: a trigger committed, or the server
  // was lost during the commit. (PostgreSQL's provider doesn't tell.)
  mayBeSaved: boolean;
}

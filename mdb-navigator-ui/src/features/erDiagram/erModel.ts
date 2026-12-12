import { DatabaseDiagram, DiagramColumn, DiagramTable } from '../../models/schema/diagram/databaseDiagram';

// A box shows at most this many rows; a longer table shows its first MAX_ROWS - 1 columns and a "+N more" row.
export const MAX_ROWS = 25;

export interface ErRow {
  // null for the "+N more" row
  column: DiagramColumn | null;
  label: string;        // the column's name, or "+12 more"
  type: string;         // the data type; '' for the "+N more" row
  isPrimaryKey: boolean;
  isForeignKey: boolean;
}

export interface ErTableModel {
  key: string;          // tableKey(schema, name)
  schema: string;
  name: string;
  title: string;        // "name", or "schema.name" when the diagram shows more than one schema
  rows: ErRow[];
}

export interface ErRelationModel {
  key: string;          // fromKey + '.' + constraint name
  name: string;
  fromKey: string;
  toKey: string;
  // The row in each table the line ends at: the first column of the key, or the "+N more" row when that column is hidden.
  fromRow: number;
  toRow: number;
  nullable: boolean;    // any referencing column can be null
  tooltip: string;      // "rental.customer_id → customer.customer_id (rental_customer_id_fkey)"; several columns joined with ", "
}

// JSON, so a name with dots, quotes or spaces can never make two tables share a key.
export function tableKey(schema: string, name: string): string {
  return JSON.stringify([schema, name]);
}

// The schemas that have tables in the diagram, in name order.
export function diagramSchemas(diagram: DatabaseDiagram): string[] {
  return [...new Set(diagram.tables.map(t => t.schema))].sort((a, b) => a.localeCompare(b));
}

// A table's rows. The foreign key marker is for the columns that hold a key.
function buildRows(table: DiagramTable, foreignKeyColumns: ReadonlySet<string>): ErRow[] {
  const shown = table.columns.length > MAX_ROWS ? table.columns.slice(0, MAX_ROWS - 1) : table.columns;
  const rows: ErRow[] = shown.map(column => ({
    column,
    label: column.name,
    type: column.dataType,
    isPrimaryKey: column.isPrimaryKey,
    isForeignKey: foreignKeyColumns.has(column.name),
  }));
  if (shown.length < table.columns.length) {
    rows.push({ column: null, label: `+${table.columns.length - shown.length} more`, type: '', isPrimaryKey: false, isForeignKey: false });
  }
  return rows;
}

// The row a line ends at: the column's own row, or the "+N more" row when the column is hidden behind it.
function rowOf(rows: ErRow[], columnName: string): number {
  const index = rows.findIndex(r => r.column?.name === columnName);
  if (index >= 0) {
    return index;
  }
  const last = rows.length - 1;
  return last >= 0 && rows[last].column === null ? last : 0;
}

// schemaFilter: null for every schema. Keys with an end outside the filter are left out.
export function buildErModel(diagram: DatabaseDiagram, schemaFilter: string | null): { tables: ErTableModel[]; relations: ErRelationModel[] } {
  const shown = diagram.tables.filter(t => schemaFilter === null || t.schema === schemaFilter);
  const shownKeys = new Set(shown.map(t => tableKey(t.schema, t.name)));
  const keys = diagram.foreignKeys.filter(k =>
    shownKeys.has(tableKey(k.fromSchema, k.fromTable)) && shownKeys.has(tableKey(k.toSchema, k.toTable)));

  // The titles carry the schema only when the diagram shows more than one, so a single-schema diagram stays short.
  const severalSchemas = new Set(shown.map(t => t.schema)).size > 1;

  const foreignKeyColumns = new Map<string, Set<string>>();
  for (const k of keys) {
    const key = tableKey(k.fromSchema, k.fromTable);
    const columns = foreignKeyColumns.get(key) ?? new Set<string>();
    k.fromColumns.forEach(c => columns.add(c));
    foreignKeyColumns.set(key, columns);
  }

  const tables: ErTableModel[] = shown.map(t => {
    const key = tableKey(t.schema, t.name);
    return {
      key,
      schema: t.schema,
      name: t.name,
      title: severalSchemas ? `${t.schema}.${t.name}` : t.name,
      rows: buildRows(t, foreignKeyColumns.get(key) ?? new Set<string>()),
    };
  });

  const byKey = new Map(tables.map(t => [t.key, t]));
  const columnsByKey = new Map(shown.map(t => [tableKey(t.schema, t.name), t.columns]));

  const relations: ErRelationModel[] = keys.map(k => {
    const fromKey = tableKey(k.fromSchema, k.fromTable);
    const toKey = tableKey(k.toSchema, k.toTable);
    const from = byKey.get(fromKey)!;
    const to = byKey.get(toKey)!;
    const fromColumns = columnsByKey.get(fromKey) ?? [];
    const pairs = k.fromColumns.map((c, i) => `${from.title}.${c} → ${to.title}.${k.toColumns[i] ?? ''}`).join(', ');
    return {
      key: `${fromKey}.${k.name}`,
      name: k.name,
      fromKey,
      toKey,
      fromRow: rowOf(from.rows, k.fromColumns[0]),
      toRow: rowOf(to.rows, k.toColumns[0]),
      nullable: k.fromColumns.some(c => fromColumns.find(col => col.name === c)?.isNullable ?? false),
      tooltip: `${pairs} (${k.name})`,
    };
  });

  return { tables, relations };
}

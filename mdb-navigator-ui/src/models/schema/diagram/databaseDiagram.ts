// What GET /api/databaseSchema/diagram/{connectionId} returns: the tables of a database with their columns, and the
// foreign keys between them.
export interface DatabaseDiagram {
  connectionId: string;
  dataSource: string;
  databaseName: string;
  tables: DiagramTable[];
  // Only keys whose both ends are among the tables.
  foreignKeys: DiagramForeignKey[];
  // True when the database has more tables than a diagram takes.
  truncated: boolean;
}

export interface DiagramTable {
  schema: string;
  name: string;
  columns: DiagramColumn[];
}

export interface DiagramColumn {
  name: string;
  dataType: string;
  isNullable: boolean;
  isPrimaryKey: boolean;
}

export interface DiagramForeignKey {
  // Empty for a SQLite key declared without a name.
  name: string;
  // The table that holds the key (the "many" side) ...
  fromSchema: string;
  fromTable: string;
  fromColumns: string[];
  // ... and the table it points to. Columns pair up by position.
  toSchema: string;
  toTable: string;
  toColumns: string[];
}

export default DatabaseDiagram;

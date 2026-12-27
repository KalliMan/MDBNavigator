export interface TableDefinitionDetails {
  connectionId: string;
  databaseName: string;
  databaseSchema: string;
  name: string;

  tableDefinitionError?: string | null;

  columns: TableColumn[];
  // null for MongoDB: the user may not list a collection's indexes. It has no constraints at all.
  indexes: TableIndex[] | null;
  constraints: TableContraint[] | null;
  // MongoDB: from how many documents the columns were read. Missing: they are the table's own.
  sampleSize?: number;
}

export interface TableColumn {
  columnName: string;
  dataType: string;
  maxLength?: number;
  isNullable: boolean;
  // MongoDB: how many of the sample's documents have the field.
  sampleCount?: number;
}

export interface TableIndex {
  indexName: string;
  isUnique: boolean;
  indexType: number; // 0=Regular 1=Unique 2=PrimaryKey 3=UniqueConstraint
  // MongoDB: its keys and options.
  detail?: string;
}

export interface TableContraint {
  constraintName: string;
  constraintType: string;
}

export default TableDefinitionDetails;

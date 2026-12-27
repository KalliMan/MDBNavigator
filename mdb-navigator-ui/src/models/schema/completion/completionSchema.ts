// Every name the editor's completion needs for one database (GET /databaseSchema/completion/{connectionId}).
export interface CompletionColumn {
  name: string;
  dataType: string;
}

export interface CompletionRelation {
  schema: string;
  name: string;
  // Only from MongoDB: how a command begins that is about it, db.films or db.getCollection("my-films").
  written?: string;
  // Tables include partitioned and foreign tables; views include materialized views.
  kind: 'table' | 'view';
  columns: CompletionColumn[];
}

export interface CompletionFunction {
  schema: string;
  name: string;
  // Synonyms only from SQL Server.
  kind: 'function' | 'procedure' | 'synonym';
}

export interface CompletionSchema {
  connectionId: string;
  databaseName: string;
  // Whether Film and film are two names. PostgreSQL's completion doesn't ask: there they always are.
  caseSensitive?: boolean;
  // The schemas an unqualified name is looked up in, in order.
  searchPath: string[];
  schemas: string[];
  relations: CompletionRelation[];
  functions: CompletionFunction[];
  // True when the server cut the lists at its caps.
  truncated: boolean;
  // Only from SQLite and MongoDB, and only when true: the server had no time or no place to read the columns of all views, or the fields of
  // all collections, and a later load may have them.
  columnsMissingForNow?: boolean;
}

import { ServerType } from '../../types/serverTypeOptions';

// What the UI needs to know about a server type's SQL. Everything that depends on the server type asks here, by the
// connection's serverType (see features/connect/connectionFeatures.ts, dialectOf); nothing else compares server types.
// Later steps of 2.8 add identifier quoting and reserved words (2.8g), the name length limit (2.8l, 2.8m) and the
// import type labels (2.8m), with their callers.
export interface SqlDialect {
  // The port a connection uses when none is typed; also the connect dialog's placeholder.
  defaultPort: number;
  // Where the tree's "Create New Table/Procedure/Function/View" scripts put the new object.
  defaultSchema: string;
  // The query editor's Monaco language.
  editorLanguage: string;
}

const POSTGRESQL: SqlDialect = {
  defaultPort: 5432,
  defaultSchema: 'public',
  // LanguageIdEnum.PG of monaco-sql-languages. A literal, so this module (and its tests, which run without a DOM)
  // doesn't load the editor.
  editorLanguage: 'pgsql',
};

// The dialect of a server type. MS SQL Server gets its own entry in 2.8b. Until then, and for no server type (a tab
// whose server is gone), PostgreSQL's: what the app did before it knew more than one server type.
export function sqlDialect(serverType: ServerType | null | undefined): SqlDialect {
  switch (serverType) {
    case ServerType.PostgreSQL:
    default:
      return POSTGRESQL;
  }
}

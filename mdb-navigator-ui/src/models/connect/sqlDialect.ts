import { ServerType } from '../../types/serverTypeOptions';

// What the UI needs to know about a server type's SQL. Everything that depends on the server type asks here, by the
// connection's serverType (see features/connect/connectionFeatures.ts, dialectOf); nothing else compares server types.
// Later steps of 2.8 add the name length limit (2.8l, 2.8m) and the import type labels (2.8m), with their callers. How names
// are quoted is not here: only completion needs it, and that is registered per editor language (completion/sqlIdentifiers.ts
// for pgsql, completion/tsqlWords.ts for sql).
export interface SqlDialect {
  // The port a connection uses when none is typed; also the connect dialog's placeholder.
  defaultPort: number;
  // Where the tree's "Create New Table/Procedure/Function/View" scripts put the new object.
  defaultSchema: string;
  // The query editor's Monaco language.
  editorLanguage: string;
  // The Edit Data dialog gives a changed value its own kind of line breaks back (CR LF is usual on SQL Server). PostgreSQL
  // has no value here: its values get LF, as they always did.
  keepLineBreaks?: true;
  // Ending a session undoes its open transaction change by change, which can take as long as the changes took
  // (PostgreSQL's takes no time, and has no value here). The activity view then says so before and after.
  slowRollback?: true;
}

const POSTGRESQL: SqlDialect = {
  defaultPort: 5432,
  defaultSchema: 'public',
  // LanguageIdEnum.PG of monaco-sql-languages. A literal, so this module (and its tests, which run without a DOM)
  // doesn't load the editor.
  editorLanguage: 'pgsql',
};

// All its own values, nothing taken over from PostgreSQL: a value a later step adds to SqlDialect must be given here too,
// or the type check fails.
const MSSQLSERVER: SqlDialect = {
  defaultPort: 1433,
  defaultSchema: 'dbo',
  // Monaco's own basic SQL language, whose keywords are T-SQL's (GO, PRINT, RAISERROR, ...): monaco-sql-languages has no
  // T-SQL mode. monacoSetup.ts imports it and adds our completion (completion/tsqlCompletionProvider.ts).
  editorLanguage: 'sql',
  keepLineBreaks: true,
  slowRollback: true,
};

// The dialect of a server type. For no server type (a tab whose server is gone), PostgreSQL's: what the app did before
// it knew more than one server type.
export function sqlDialect(serverType: ServerType | null | undefined): SqlDialect {
  switch (serverType) {
    case ServerType.MSSQLServer:
      return MSSQLSERVER;
    case ServerType.PostgreSQL:
    default:
      return POSTGRESQL;
  }
}

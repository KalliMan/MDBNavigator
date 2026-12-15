import { ServerType } from '../../types/serverTypeOptions';
import type { ImportColumnTypeOption } from '../csvImport/csvImport';

// What the UI needs to know about a server type's SQL. Everything that depends on the server type asks here, by the
// connection's serverType (see features/connect/connectionFeatures.ts, dialectOf); nothing else compares server types.
// How names are quoted is not here: only completion needs it, and that is registered per editor language (completion/sqlIdentifiers.ts
// for pgsql, completion/tsqlWords.ts for sql).
export interface SqlDialect {
  // The port a connection uses when none is typed; also the connect dialog's placeholder.
  defaultPort: number;
  // Where the tree's "Create New Table/Procedure/Function/View" scripts put the new object.
  defaultSchema: string;
  // The query editor's Monaco language.
  editorLanguage: string;
  // The longest table or column name, where it isn't PostgreSQL's 63 (models/tableCopy/tableCopyLimits.ts and
  // models/csvImport/csvImportLimits.ts).
  tableNameMaxLength?: number;
  // The types a CSV import can give a new column, where they don't have PostgreSQL's names (IMPORT_COLUMN_TYPES).
  importColumnTypes?: ImportColumnTypeOption[];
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
  tableNameMaxLength: 128,
  // SqlServerImportColumn.cs makes them. Without Jsonb: it would be a second nvarchar(max).
  importColumnTypes: [
    { value: 'Text', text: 'nvarchar(max)' }, { value: 'Integer', text: 'int' }, { value: 'BigInt', text: 'bigint' },
    { value: 'Numeric', text: 'decimal' }, { value: 'Boolean', text: 'bit' }, { value: 'Date', text: 'date' },
    { value: 'Timestamp', text: 'datetime2' }, { value: 'TimestampTz', text: 'datetimeoffset' }, { value: 'Uuid', text: 'uniqueidentifier' },
  ],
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

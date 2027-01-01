import { ServerType } from '../../types/serverTypeOptions';
import type { ImportColumnTypeOption } from '../csvImport/csvImport';
import type { EncryptionMode } from './encryption';

// What the UI needs to know about a server type's SQL. Everything that depends on the server type asks here, by the
// connection's serverType (see features/connect/connectionFeatures.ts, dialectOf); nothing else compares server types.
// How names are quoted is not here: only completion needs it, and that is registered per editor language (completion/sqlIdentifiers.ts
// for pgsql, completion/tsql/tsqlWords.ts for sql, completion/mysql/mysqlWords.ts for mysql, completion/sqlite/sqliteWords.ts for sqlite; for oracle the server
// says which names need quotes).
export interface SqlDialect {
  // SQLite: its databases are files on the app's own server, so there is no host, port, user, password or encryption: the
  // connect dialog asks for nothing and the connection can't be saved. defaultPort and encryption then mean nothing. Missing:
  // it is a server on a network.
  usesNetwork?: false;
  // MongoDB runs without users unless its administrator switched them on: the user, and with it the password, may stay empty.
  // Missing: both are needed.
  signInOptional?: true;
  // MongoDB: a user belongs to a database, so the connect dialog's Database is also where the server looks the user up. Missing:
  // it is only the database opened first.
  databaseHint?: string;
  // Oracle: the connect dialog's Database is the name of a service, and needed; the databases of the tree are the schemas in it.
  // Missing: it is a database, and optional. Keep in sync with ServerTypes.DatabaseIsService. Ask databaseIsService, not this.
  databaseIsService?: true;
  // The port a connection uses when none is typed; also the connect dialog's placeholder.
  defaultPort: number;
  // Where the tree's "Create New Table/Procedure/Function/View" scripts put the new object. Ask newObjectSchema, not this.
  defaultSchema: string;
  // The query editor's Monaco language.
  editorLanguage: string;
  // A database that every server has, for a script about another one. Missing: any other one of the list.
  serverDatabase?: string;
  // The longest table or column name, where it isn't PostgreSQL's 63 (models/tableCopy/tableCopyLimits.ts and
  // models/csvImport/csvImportLimits.ts).
  tableNameMaxLength?: number;
  // The types a CSV import can give a new column, where they don't have PostgreSQL's names (IMPORT_COLUMN_TYPES).
  importColumnTypes?: ImportColumnTypeOption[];
  // SQLite: a number is a 64-bit whole number or a double, and a CSV import refuses a value with more digits and drops a +. So a
  // column with such values, long numbers or phone numbers, starts as text. Missing: it has decimals of any length.
  numbersAreDoubles?: true;
  // SQLite: a primary key can only be given when the table is made, so nothing advises to add one later. Missing: it can.
  primaryKeyOnlyAtStart?: true;
  // SQLite: a copy within the type makes the new table from the source's own definition, so its checks and UNIQUE come along (the hint in the Copy Table
  // dialog). Missing: only the columns and the primary key do.
  copyKeepsChecks?: true;
  // Ending a session undoes its open transaction change by change, which can take as long as the changes took
  // (PostgreSQL's takes no time, and has no value here): SQL Server, InnoDB on MySQL and MariaDB, and Oracle. The activity view then
  // says so before and after.
  slowRollback?: true;
  // MySQL and MariaDB: a table can have a storage engine that can't undo changes, so what a trigger wrote to one stays after a
  // rollback. Missing: a rollback undoes everything.
  tablesWithoutTransactions?: true;
  // MySQL: a database has no schemas inside it, the two are the same, so nothing shows or asks for one. Missing: it has them.
  hasSchemas?: false;
  // MongoDB: what the tree calls its tables and their columns. Missing: tables and columns. Ask objectNames, not this.
  objectNames?: ObjectNames;
  // MongoDB: a write changes documents, and the texts of a run count them as such. Missing: records. Ask changesDocuments, not this.
  changesDocuments?: true;
  // SQLite and MongoDB: no procedures and no functions of the user's, so the tree has no folders for them. Missing: it has them.
  hasRoutines?: false;
  // Oracle: procedures and functions can be grouped in packages, which have a folder of their own in the tree. Missing: there are none. Ask
  // hasPackages, not this.
  hasPackages?: true;
  // Oracle, for now (2.21l): Convert to… can't read its procedures, functions and views yet, and can't make any there. Missing: it can. Ask
  // convertsObjects, not this.
  convertsObjects?: false;
  // Oracle: right after the server's start the definition of a table or view can take most of a minute. Missing: it comes at once. Ask
  // hasSlowDefinitions, not this.
  slowDefinitions?: true;
  // Oracle: an empty text is NULL there, so Edit Data makes NULL of one that is typed (the server's side is EmptyAsNull in OracleTableEdits.cs).
  // Missing: the two are different. Ask emptyTextIsNull, not this.
  emptyTextIsNull?: true;
  // Explain Analyze runs only a query, in a read-only transaction in which the server refuses any change (MySQL, MariaDB and Oracle:
  // docs/api.md, "plan"), so the user isn't asked first. Missing: it runs the statement and rolls it back, and asks first
  // when the statement may change data (AnalyzeConfirm).
  analyzeReadOnly?: true;
  // SQLite: Explain, but no Explain Analyze: it can't measure a statement's steps. The button isn't there, and Shift+F7 does
  // nothing. Missing: it has both, where it has the feature Plan.
  hasAnalyze?: false;
  // A table left out of the table sizes isn't in the Locks tab either (MySQL and MariaDB: one that another session is making
  // with CREATE TABLE ... SELECT, which MariaDB counts), so the sizes don't point there. Missing: the Locks tab shows its lock.
  lockedTablesInLocks?: false;
  // MongoDB: its commands are written as JavaScript, so a comment is too. Missing: SQL's two dashes. Ask lineComment, not this.
  lineComment?: string;
  // MongoDB: its commands aren't SQL, so nothing calls them that (the assistant's texts). Missing: they are. Ask writesSql, not this.
  notSql?: true;
  // What "New query" starts with. Missing: a select (contexts/commandQuery/newQueryText.ts).
  newQueryText?: string;
  // How a connection is encrypted, in the words of the server type's own tools (pgAdmin, SSMS): the connect dialog's label,
  // the mode a new connection starts with (the same as the server's default: ConnectionEncryption.DefaultFor), the choices
  // and what each one does.
  encryption: { label: string; defaultMode: EncryptionMode; options: { value: EncryptionMode; text: string; hint: string }[] };
}

// What a server type calls the things of its tree: one of them in a sentence, their folder, and the folder of what each is made of.
export interface ObjectNames {
  table: string;
  tables: string;
  columns: string;
}

const TABLE_NAMES: ObjectNames = { table: 'table', tables: 'Tables', columns: 'Columns' };

const POSTGRESQL: SqlDialect = {
  defaultPort: 5432,
  defaultSchema: 'public',
  serverDatabase: 'postgres',
  // LanguageIdEnum.PG of monaco-sql-languages. A literal, so this module (and its tests, which run without a DOM)
  // doesn't load the editor.
  editorLanguage: 'pgsql',
  // pgAdmin's "SSL mode", without disable, allow and verify-ca (docs/plans/2.9-tls-certificates.md, decisions 2 and 3).
  encryption: {
    label: 'SSL mode',
    defaultMode: 'prefer',
    options: [
      { value: 'prefer', text: 'prefer', hint: 'Encrypted if the server offers it. The certificate is not checked.' },
      { value: 'require', text: 'require', hint: 'Always encrypted. The certificate is not checked.' },
      { value: 'verify-full', text: 'verify-full', hint: 'Always encrypted. The certificate and its host name are checked.' },
    ],
  },
};

// All its own values, nothing taken over from PostgreSQL: a value a later step adds to SqlDialect must be given here too,
// or the type check fails.
const MSSQLSERVER: SqlDialect = {
  defaultPort: 1433,
  defaultSchema: 'dbo',
  serverDatabase: 'master',
  // Monaco's own basic SQL language, whose keywords are T-SQL's (GO, PRINT, RAISERROR, ...): monaco-sql-languages has no
  // T-SQL mode. monacoSetup.ts imports it and adds our completion (completion/tsql/tsqlCompletionProvider.ts).
  editorLanguage: 'sql',
  tableNameMaxLength: 128,
  // SqlServerImportColumn.cs makes them. Without Jsonb: it would be a second nvarchar(max).
  importColumnTypes: [
    { value: 'Text', text: 'nvarchar(max)' }, { value: 'Integer', text: 'int' }, { value: 'BigInt', text: 'bigint' },
    { value: 'Numeric', text: 'decimal' }, { value: 'Boolean', text: 'bit' }, { value: 'Date', text: 'date' },
    { value: 'Timestamp', text: 'datetime2' }, { value: 'TimestampTz', text: 'datetimeoffset' }, { value: 'Uuid', text: 'uniqueidentifier' },
  ],
  slowRollback: true,
  // SSMS's "Encryption" (Optional left out). Whether the certificate is checked is the box "Trust server certificate" for
  // Mandatory; Strict always checks.
  encryption: {
    label: 'Encryption',
    defaultMode: 'mandatory',
    options: [
      { value: 'mandatory', text: 'Mandatory', hint: 'Always encrypted.' },
      { value: 'strict', text: 'Strict', hint: 'For SQL Server 2022 and Azure SQL. The certificate is always checked.' },
    ],
  },
};

// MySQL and MariaDB.
const MYSQL: SqlDialect = {
  defaultPort: 3306,
  hasSchemas: false,
  analyzeReadOnly: true,
  slowRollback: true,
  tablesWithoutTransactions: true,
  lockedTablesInLocks: false,
  // newObjectSchema gives the database instead.
  defaultSchema: '',
  tableNameMaxLength: 64,
  // MySqlImportColumn.cs makes them. Neither server has a type that keeps an offset: a moment is stored in UTC.
  importColumnTypes: [
    { value: 'Text', text: 'longtext' }, { value: 'Integer', text: 'int' }, { value: 'BigInt', text: 'bigint' },
    { value: 'Numeric', text: 'decimal' }, { value: 'Boolean', text: 'boolean' }, { value: 'Date', text: 'date' },
    { value: 'Timestamp', text: 'datetime' }, { value: 'TimestampTz', text: 'datetime (UTC)' }, { value: 'Uuid', text: 'char(36)' },
    { value: 'Jsonb', text: 'json' },
  ],
  // LanguageIdEnum.MYSQL of monaco-sql-languages, with our colours (mysqlLanguage.ts).
  editorLanguage: 'mysql',
  // MySQL's own names (--ssl-mode). VERIFY_CA is left out, as PostgreSQL's verify-ca is.
  encryption: {
    label: 'SSL mode',
    defaultMode: 'prefer',
    options: [
      { value: 'prefer', text: 'PREFERRED', hint: 'Encrypted if the server offers it. The certificate is not checked.' },
      { value: 'require', text: 'REQUIRED', hint: 'Always encrypted. The certificate is not checked.' },
      { value: 'verify-full', text: 'VERIFY_IDENTITY', hint: 'Always encrypted. The certificate and its host name are checked.' },
    ],
  },
};

const SQLITE: SqlDialect = {
  usesNetwork: false,
  // 0 is what the API wants, and what the dialog takes for "no port yet": another type then puts its own default there.
  defaultPort: 0,
  // Never shown and never sent (toConnectionSettings).
  encryption: { label: '', defaultMode: 'prefer', options: [] },
  hasSchemas: false,
  hasRoutines: false,
  hasAnalyze: false,
  // SQLite's own name for the opened file (SqliteSchemaReader.MainSchema). The API wants it; the scripts don't show it.
  defaultSchema: 'main',
  // SQLite has no limit. This one is the API's for every type (CsvImportLimits.cs, TableCopyLimits.cs).
  tableNameMaxLength: 128,
  // SqliteImportColumn.cs makes them. SQLite has no more: dates are texts, and true and false the numbers 1 and 0.
  importColumnTypes: [
    { value: 'Text', text: 'text' }, { value: 'Integer', text: 'integer' }, { value: 'Numeric', text: 'real' },
    { value: 'Boolean', text: 'boolean (1 or 0)' },
  ],
  numbersAreDoubles: true,
  primaryKeyOnlyAtStart: true,
  copyKeepsChecks: true,
  // Our own (monacoSetup.ts, sqliteLanguage.ts): neither Monaco nor monaco-sql-languages has one.
  editorLanguage: 'sqlite',
};

const MONGODB: SqlDialect = {
  defaultPort: 27017,
  signInOptional: true,
  databaseHint: "Optional: the user's database (admin)",
  objectNames: { table: 'collection', tables: 'Collections', columns: 'Fields' },
  changesDocuments: true,
  notSql: true,
  // The API gives the database's name as the schema, as MySQL's does.
  hasSchemas: false,
  hasRoutines: false,
  hasAnalyze: false,
  defaultSchema: '',
  // Our own (monacoSetup.ts, mongoLanguage.ts): the commands are read as data, so JavaScript's words would promise too much.
  editorLanguage: 'mongodb',
  lineComment: '//',
  newQueryText: 'db.{collection}.find({})',
  // MongoDB's drivers and tools only know "TLS" on or off. These are PostgreSQL's three choices, in its words, which the API's messages use too.
  encryption: {
    label: 'SSL mode',
    defaultMode: 'prefer',
    options: [
      { value: 'prefer', text: 'prefer', hint: 'Encrypted if the server offers it. The certificate is not checked.' },
      { value: 'require', text: 'require', hint: 'Always encrypted. The certificate is not checked.' },
      { value: 'verify-full', text: 'verify-full', hint: 'Always encrypted. The certificate and its host name are checked.' },
    ],
  },
};

const ORACLE: SqlDialect = {
  defaultPort: 1521,
  databaseIsService: true,
  databaseHint: 'For example FREEPDB1',
  // The API gives the schema's name as the database's, as MySQL's does.
  hasSchemas: false,
  hasPackages: true,
  convertsObjects: false,
  slowDefinitions: true,
  emptyTextIsNull: true,
  analyzeReadOnly: true,
  slowRollback: true,
  defaultSchema: '',
  // Oracle counts bytes; the provider does too when a table is made.
  tableNameMaxLength: 128,
  // OracleImportColumn.cs makes them. Without Jsonb: only newer servers have a JSON type, and a CLOB keeps the text as it is.
  importColumnTypes: [
    { value: 'Text', text: 'CLOB' }, { value: 'Integer', text: 'NUMBER(10)' }, { value: 'BigInt', text: 'NUMBER(19)' },
    { value: 'Numeric', text: 'NUMBER' }, { value: 'Boolean', text: 'BOOLEAN or NUMBER(1)' }, { value: 'Date', text: 'DATE' },
    { value: 'Timestamp', text: 'TIMESTAMP' }, { value: 'TimestampTz', text: 'TIMESTAMP WITH TIME ZONE' }, { value: 'Uuid', text: 'VARCHAR2(36)' },
  ],
  // Ours: neither Monaco nor monaco-sql-languages has one (editor/oracleLanguage.ts).
  editorLanguage: 'oracle',
  // Oracle has two kinds of encryption: its own on the normal port, and TLS on another. Named by what they do.
  encryption: {
    label: 'Encryption',
    defaultMode: 'prefer',
    options: [
      { value: 'prefer', text: 'Preferred', hint: "Oracle's own encryption, unless the server refuses it. The server is not checked." },
      { value: 'require', text: 'Required', hint: "Always encrypted with Oracle's own encryption. The server is not checked." },
      { value: 'verify-full', text: 'TLS, certificate checked', hint: 'For a TLS port, usually 2484. The certificate and its host name are checked.' },
    ],
  },
};

// Whether a connection goes to a server on a network. Hides the undefined of the optional field, as the next three do.
export function usesNetwork(dialect: SqlDialect): boolean {
  return dialect.usesNetwork !== false;
}

export function isSignInOptional(dialect: SqlDialect): boolean {
  return dialect.signInOptional === true;
}

// Whether the connection's database is a service name, which is needed (Oracle).
export function databaseIsService(dialect: SqlDialect): boolean {
  return dialect.databaseIsService === true;
}

export function objectNames(dialect: SqlDialect): ObjectNames {
  return dialect.objectNames ?? TABLE_NAMES;
}

export function changesDocuments(dialect: SqlDialect): boolean {
  return dialect.changesDocuments === true;
}

// What begins a comment that goes to the end of its line.
export function lineComment(dialect: SqlDialect): string {
  return dialect.lineComment ?? '--';
}

export function writesSql(dialect: SqlDialect): boolean {
  return dialect.notSql !== true;
}

export function hasRoutines(dialect: SqlDialect): boolean {
  return dialect.hasRoutines !== false;
}

export function hasPackages(dialect: SqlDialect): boolean {
  return dialect.hasPackages === true;
}

export function convertsObjects(dialect: SqlDialect): boolean {
  return dialect.convertsObjects !== false;
}

export function hasSlowDefinitions(dialect: SqlDialect): boolean {
  return dialect.slowDefinitions === true;
}

export function emptyTextIsNull(dialect: SqlDialect): boolean {
  return dialect.emptyTextIsNull === true;
}

export function hasAnalyze(dialect: SqlDialect): boolean {
  return dialect.hasAnalyze !== false;
}

// Whether a database has schemas inside it (PostgreSQL and SQL Server do). Hides the undefined of the optional field.
export function hasSchemas(dialect: SqlDialect): boolean {
  return dialect.hasSchemas !== false;
}

// The schema a request for a new object's script names. Where the schema is the database (MySQL and MariaDB, which have no
// default schema), that is the database: the API wants a schema, and refuses any other there.
export function newObjectSchema(dialect: SqlDialect, databaseName: string): string {
  return dialect.defaultSchema || databaseName;
}

// The dialect of a server type. For no server type (a tab whose server is gone), PostgreSQL's: what the app did before
// it knew more than one server type.
export function sqlDialect(serverType: ServerType | null | undefined): SqlDialect {
  switch (serverType) {
    case ServerType.MySQL:
      return MYSQL;
    case ServerType.SQLite:
      return SQLITE;
    case ServerType.MongoDB:
      return MONGODB;
    case ServerType.Oracle:
      return ORACLE;
    case ServerType.MSSQLServer:
      return MSSQLSERVER;
    case ServerType.PostgreSQL:
    default:
      return POSTGRESQL;
  }
}

// The two tables of /copy-tables/. The facts are from docs/specs/copy-across-types.md ("What a new table's column
// becomes", "SQLite as the target", "Later"): when they change there, change them here too.
// `text between backticks` is shown as code.

export const TYPE_COLUMNS = ['PostgreSQL', 'MS SQL Server', 'MySQL, MariaDB', 'Oracle', 'SQLite'];

export const TYPES: readonly string[][] = [
  ['`boolean`', '`bit`', '`tinyint(1)`', '`BOOLEAN`, or `NUMBER(1)` before 23', '`boolean`'],
  ['`integer`', '`int`', '`int`', '`NUMBER(10)`', '`integer`'],
  ['`numeric(10,2)`', '`decimal(10,2)`', '`decimal(10,2)`', '`NUMBER(10,2)`', '`decimal(10,2)`'],
  ['`varchar(100)`', '`nvarchar(100)`', '`varchar(100)`', '`VARCHAR2(100 CHAR)`', '`varchar(100)`'],
  ['`text`', '`nvarchar(max)`', '`longtext`', '`CLOB`', '`text`'],
  ['`timestamptz`', '`datetimeoffset(6)`', '`datetime(6)`, in UTC', '`TIMESTAMP(6) WITH TIME ZONE`', '`text`'],
  ['`uuid`', '`uniqueidentifier`', '`char(36)`, or `uuid` in MariaDB', '`VARCHAR2(36 CHAR)`', '`text`'],
  ['`jsonb`', '`nvarchar(max)`', '`json`', '`JSON`, or `CLOB` before 21', '`text`'],
  ['`text[]`, an array', '`nvarchar(max)`, as text', '`longtext`, as text', '`CLOB`, as text', '`text`'],
];

export const STATUS: readonly { what: string; today: string; later?: string }[] = [
  { what: 'One table with its rows', today: 'Yes, in every direction between the SQL databases' },
  { what: 'Many tables at once', today: 'Up to 200 tables of one schema' },
  { what: 'Rows into an existing table', today: 'Add them, or with Copy Tables replace the old rows' },
  { what: 'Primary key, NOT NULL, automatic numbering', today: 'Yes. The guide names the exceptions' },
  { what: 'Column types', today: 'Picked for you. Change them in the script', later: 'Pick a type in the review' },
  { what: 'Simple indexes, unique constraints, foreign keys', today: 'You add them afterwards', later: 'Copy them too' },
  { what: 'Defaults', today: 'You add them afterwards', later: 'Copy fixed values, such as 0' },
  { what: 'Triggers, checks, formulas of computed columns', today: 'Not copied. Computed values are' },
  { what: 'Views', today: 'Rewritten by the AI assistant. You check the result' },
  { what: 'Procedures and functions', today: 'Rewritten by the AI assistant. SQLite and MongoDB have none', later: "Oracle's packages" },
  { what: 'MongoDB collections', today: 'No', later: 'Copy to and from tables' },
  { what: 'Checking a finished copy', today: 'Compare the number of rows yourself', later: 'Compare two tables row by row' },
];

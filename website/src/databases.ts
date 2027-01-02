// What the website says about each database: the overview (/databases/) and the page of each one. The truth is in the
// providers ("Features" in src/Providers/*/Provider/*Provider.cs) and in the README: when a feature changes there, change
// it here too. "Still to come" is from the "Later" lists of docs/specs/ and from docs/ROADMAP.md.
// `text between backticks` is shown as code.

import { ORACLE_PICTURE } from './components/startPageMedia';

export type DatabaseId = 'postgresql' | 'sql-server' | 'mysql' | 'oracle' | 'sqlite' | 'mongodb';

export interface DatabaseFeature {
  name: string;
  text: string;
}

export interface DatabaseInfo {
  id: DatabaseId;            // also the last part of its address
  name: string;
  // The overview's card.
  card: { versions: string; text: string };
  // For search engines: at most 60 and 160 characters.
  title: string;
  description: string;
  heading: string;
  lead: string;
  facts: { name: string; text: string }[];
  works: { title: string; features: DatabaseFeature[] }[];
  later: string[];
  know: string[];
  move: { title: string; text: string };
  inDemo: boolean;           // the second button is then "Try the demo", otherwise "Move tables to or from it"
  picture?: typeof ORACLE_PICTURE;   // below the facts
}

export const databasePath = (id: DatabaseId) => `/databases/${id}/`;

export const DATABASES: readonly DatabaseInfo[] = [
  {
    id: 'postgresql',
    name: 'PostgreSQL',
    card: {
      versions: 'The most complete',
      text: 'The database the app was first built for. Everything in the table below works.',
    },
    title: 'PostgreSQL client in your browser: MDB Navigator',
    description: 'What MDB Navigator does with PostgreSQL: queries, plans with real times, ER diagrams, data editing, table copies to other databases, and what is still to come.',
    heading: 'PostgreSQL in your browser',
    lead: 'Run queries with results that stream in, see why one is slow, change rows, and move tables to another database or back.',
    facts: [
      { name: 'Versions', text: 'No set minimum, tested on 17' },
      { name: 'Sign-in', text: 'User name and password' },
      { name: 'In the live demo', text: 'Yes, read-only' },
    ],
    works: [
      {
        title: 'Write and run',
        features: [
          { name: 'Scripts', text: 'They run statement by statement, as in psql. Each result gets its own tab' },
          { name: 'Messages', text: 'What `RAISE NOTICE` says and the warnings, as they happen' },
          { name: 'Errors', text: 'With detail and hint, and marked at their place in the editor' },
          { name: 'Autocomplete', text: 'Knows your schemas, tables, columns and functions' },
          { name: 'AI assistant', text: 'Writes, explains and fixes queries' },
        ],
      },
      {
        title: 'Look around',
        features: [
          { name: 'Tree', text: 'Databases, schemas, tables with columns and indexes, views, functions and procedures' },
          { name: 'ER diagram', text: "A database's tables and the foreign keys between them" },
          { name: 'Query plan', text: 'Explain, and Explain Analyze with real times. A change that it runs is taken back' },
          { name: 'Server activity', text: 'Sessions, locks and table sizes. Cancel a query or end a session' },
        ],
      },
      {
        title: 'Change and move data',
        features: [
          { name: 'Edit data', text: 'Change rows in the grid and review the statements first' },
          { name: 'Import', text: 'CSV and Excel files, into a new or an existing table' },
          { name: 'Copy tables', text: 'To another PostgreSQL server, and to and from MS SQL Server, MySQL, MariaDB, Oracle and SQLite' },
          { name: 'Convert', text: 'Views, procedures and functions, with the AI assistant' },
          { name: 'Databases', text: 'Scripts to create, rename and drop one' },
        ],
      },
    ],
    later: [
      'Copying a partitioned table as a partitioned table. Today the copy is one ordinary table with all the rows',
    ],
    know: [
      'Editing rows in the grid needs a table with a primary key.',
      'A copy to another PostgreSQL server also keeps defaults and the exact types. A copy to another kind of database does not.',
      'You see what your database user may see. Other sessions may need more rights.',
    ],
    move: { title: 'Move tables to or from PostgreSQL', text: 'The copy works in both directions with the other SQL databases, and a review shows every column first.' },
    inDemo: true,
  },
  {
    id: 'sql-server',
    name: 'MS SQL Server',
    card: {
      versions: '2019 or later',
      text: "T-SQL scripts with GO, plans with the indexes a query misses, and the server's messages.",
    },
    title: 'MS SQL Server client in your browser: MDB Navigator',
    description: 'What MDB Navigator does with MS SQL Server: T-SQL scripts with GO, query plans, data editing, table copies to other databases, and what is still to come.',
    heading: 'MS SQL Server in your browser',
    lead: 'Run T-SQL scripts, see the plan of each statement, change rows, and move tables to another database or back. On Windows, Mac or Linux.',
    facts: [
      { name: 'Versions', text: '2019 or later, tested on 2022' },
      { name: 'Sign-in', text: 'SQL Server login: user name and password' },
      { name: 'In the live demo', text: 'Yes, read-only' },
    ],
    works: [
      {
        title: 'Write and run',
        features: [
          { name: 'Scripts', text: 'They run batch by batch, split at `GO`, as in Management Studio' },
          { name: 'Messages', text: 'What `PRINT` and `RAISERROR` say, as it happens' },
          { name: 'Autocomplete', text: "Also procedures after `EXEC`, and the script's own variables and temporary tables" },
          { name: 'AI assistant', text: 'Writes, explains and fixes queries' },
        ],
      },
      {
        title: 'Look around',
        features: [
          { name: 'Tree', text: 'Databases, tables with columns, indexes and constraints, views, procedures and functions' },
          { name: 'ER diagram', text: "A database's tables and the foreign keys between them" },
          { name: 'Query plan', text: "A plan for each statement of a batch, with the server's warnings and the indexes it misses" },
          { name: 'Server activity', text: 'Sessions, locks and table sizes. End a session' },
        ],
      },
      {
        title: 'Change and move data',
        features: [
          { name: 'Edit data', text: 'Change rows in the grid and review the statements first' },
          { name: 'Import', text: 'CSV and Excel files, into a new or an existing table' },
          { name: 'Copy tables', text: 'To another SQL Server, and to and from PostgreSQL, MySQL, MariaDB, Oracle and SQLite' },
          { name: 'Convert', text: 'Views, procedures and functions, with the AI assistant' },
          { name: 'Databases', text: 'Scripts to create, rename and drop one' },
        ],
      },
    ],
    later: [
      'Signing in with Windows or Microsoft Entra ID',
      'Connecting to a named instance by its name',
      '`GO` with a number, to run a batch several times',
    ],
    know: [
      'You connect by host and port.',
      "You can end another session, but not stop only its query: T-SQL has no command for that.",
      'Editing rows in the grid needs a table with a primary key.',
      'Azure SQL Database and Managed Instance should work, but are not tested.',
    ],
    move: { title: 'Move tables to or from MS SQL Server', text: 'The copy works in both directions with the other SQL databases, and a review shows every column first.' },
    inDemo: true,
  },
  {
    id: 'mysql',
    name: 'MySQL and MariaDB',
    card: {
      versions: 'MySQL 8.4, MariaDB 11.4, or later',
      text: 'One entry for both. The app recognises which of the two it is connected to.',
    },
    title: 'MySQL and MariaDB client in your browser: MDB Navigator',
    description: 'What MDB Navigator does with MySQL and MariaDB: scripts, query plans, data editing, table copies to other databases, and what is still to come.',
    heading: 'MySQL and MariaDB in your browser',
    lead: 'Run scripts, see why a query is slow, change rows, and move tables to another database or back. The app recognises which of the two it is connected to.',
    facts: [
      { name: 'Versions', text: 'MySQL 8.4 or later, MariaDB 11.4 or later' },
      { name: 'Sign-in', text: 'User name and password' },
      { name: 'In the live demo', text: 'Yes: MariaDB, read-only' },
    ],
    works: [
      {
        title: 'Write and run',
        features: [
          { name: 'Scripts', text: 'They run statement by statement, and `DELIMITER` works' },
          { name: 'Messages', text: "The server's warnings, and how many rows each statement changed" },
          { name: 'Autocomplete', text: 'Also procedures after `CALL`, and the columns of an `INSERT`' },
          { name: 'AI assistant', text: 'Writes, explains and fixes queries' },
        ],
      },
      {
        title: 'Look around',
        features: [
          { name: 'Tree', text: 'Databases, tables with columns, indexes and constraints, views, procedures and functions' },
          { name: 'ER diagram', text: "A database's tables and the foreign keys between them" },
          { name: 'Query plan', text: 'Explain, and Explain Analyze with real times, which takes only queries and runs them read-only' },
          { name: 'Server activity', text: 'Sessions, locks and table sizes. Cancel a query or end a session' },
        ],
      },
      {
        title: 'Change and move data',
        features: [
          { name: 'Edit data', text: 'Change rows in the grid and review the statements first' },
          { name: 'Import', text: 'CSV and Excel files, into a new or an existing table' },
          { name: 'Copy tables', text: 'Between MySQL and MariaDB, and to and from PostgreSQL, MS SQL Server, Oracle and SQLite' },
          { name: 'Convert', text: 'Views, procedures and functions, with the AI assistant' },
          { name: 'Databases', text: 'Scripts to create, rename and drop one' },
        ],
      },
    ],
    later: [
      'Events and triggers in the tree',
      "MariaDB's sequences",
      'MariaDB accounts that sign in with `ed25519` or `parsec`',
      'Stopping a query on Amazon RDS with its own command',
      'Procedures in a script without `DELIMITER`',
    ],
    know: [
      'Tested on MySQL 8.4 and MariaDB 11.8.',
      "These servers can't rename a database, so the script moves its tables into a new one.",
      'Statements such as `CREATE TABLE` save an open transaction. That is a rule of the server.',
      'Editing rows in the grid needs a table with a primary key.',
    ],
    move: { title: 'Move tables to or from MySQL and MariaDB', text: 'The copy works in both directions with the other SQL databases, and a review shows every column first.' },
    inDemo: true,
  },
  {
    id: 'oracle',
    name: 'Oracle',
    card: {
      versions: '19c or later',
      text: 'SQL and PL/SQL, packages in the tree, and the output of DBMS_OUTPUT.',
    },
    title: 'Oracle client in your browser: MDB Navigator',
    description: 'What MDB Navigator does with Oracle Database: SQL and PL/SQL, packages, query plans, table copies to other databases, and what is still to come.',
    heading: 'Oracle in your browser',
    lead: 'Browse schemas and packages, run SQL and PL/SQL, see why a query is slow, and move tables to another database or back.',
    facts: [
      { name: 'Versions', text: '19c or later, tested on 21 and 23' },
      { name: 'Sign-in', text: 'User name, password and service name' },
      { name: 'In the live demo', text: 'No. Run your own copy to try it' },
    ],
    works: [
      {
        title: 'Write and run',
        features: [
          { name: 'SQL and PL/SQL', text: 'A `/` on its own line ends a block, as in SQL*Plus' },
          { name: 'Messages', text: 'What `DBMS_OUTPUT` prints, and the mistakes in a procedure or package you create' },
          { name: 'Autocomplete', text: "Knows the schema's tables and columns, and what is in a package" },
          { name: 'AI assistant', text: 'Writes, explains and fixes queries' },
          { name: 'Scripts', text: "For tables, views, procedures, functions and packages, from the tree's menus" },
        ],
      },
      {
        title: 'Look around',
        features: [
          { name: 'Tree', text: 'Schemas with tables, views, procedures, functions and packages' },
          { name: 'ER diagram', text: "A schema's tables and the foreign keys between them" },
          { name: 'Query plan', text: 'Explain for queries and changes. Explain Analyze runs a query read-only and shows real times' },
          { name: 'Server activity', text: 'Sessions, locks and table sizes' },
        ],
      },
      {
        title: 'Change and move data',
        features: [
          { name: 'Edit data', text: 'Change rows in the grid and review the statements first' },
          { name: 'Import', text: 'CSV and Excel files, into a new or an existing table' },
          { name: 'Copy tables', text: 'To another Oracle server, and to and from PostgreSQL, MS SQL Server, MySQL, MariaDB and SQLite' },
          { name: 'Convert', text: 'Views, procedures and functions, with the AI assistant' },
        ],
      },
    ],
    later: [
      'Sequences, synonyms, triggers and types in the tree',
      'Creating and dropping a schema',
      'Converting packages to other databases',
      'Signing in with a wallet or a client certificate, and as SYSDBA',
      'Connecting by SID',
      'Output that appears while a block is still running',
      'Sessions of every instance of a cluster',
      'A test on a real 19c server',
    ],
    know: [
      'Each statement is saved at once, unless your script has a `COMMIT` or `ROLLBACK` of its own.',
      "Explain Analyze, and the sessions and locks, need rights that ordinary users don't have.",
      'To Oracle an empty text is NULL. A table copied into it follows that, and the review says so.',
      'Names with small letters need double quotes in your queries.',
      "Oracle's driver is free but not open source. You can build the app without it.",
    ],
    move: { title: 'Move tables to or from Oracle', text: 'The copy works in both directions with the other SQL databases, and a review shows every column first.' },
    inDemo: false,
    picture: ORACLE_PICTURE,
  },
  {
    id: 'sqlite',
    name: 'SQLite',
    card: {
      versions: 'Files in a folder you name',
      text: 'Each file opens like a database. Read-only until the administrator allows changes.',
    },
    title: 'SQLite files in your browser: MDB Navigator',
    description: 'What MDB Navigator does with SQLite files: queries, ER diagrams, data editing, table copies to and from other databases, and what is still to come.',
    heading: 'SQLite files in your browser',
    lead: 'Name a folder on the server, and each SQLite file in it opens like a database: query it, draw its tables, and move them to another database.',
    facts: [
      { name: 'Files', text: '`.db`, `.sqlite` and `.sqlite3`' },
      { name: 'Sign-in', text: 'None for the files. Every user of the app sees them' },
      { name: 'In the live demo', text: 'No. Run your own copy to try it' },
    ],
    works: [
      {
        title: 'Write and run',
        features: [
          { name: 'Scripts', text: 'With Stop and a time limit, as on a server. A mistake is marked at its place' },
          { name: 'Autocomplete', text: "Knows the file's tables and columns, and SQLite's own functions" },
          { name: 'AI assistant', text: 'Writes, explains and fixes queries' },
        ],
      },
      {
        title: 'Look around',
        features: [
          { name: 'Tree', text: 'Files with their tables, columns, indexes and views' },
          { name: 'ER diagram', text: "A file's tables and the foreign keys between them" },
          { name: 'Query plan', text: 'Explain, with a sentence on what each step does' },
        ],
      },
      {
        title: 'Change and move data',
        features: [
          { name: 'Copy tables', text: 'From a file to any of the SQL databases' },
          { name: 'Convert', text: 'Views, with the AI assistant' },
          { name: 'If the administrator allows changes', text: 'Edit data, import CSV and Excel, and copy tables into a file' },
        ],
      },
    ],
    later: [
      'Uploading your own file, and downloading it again',
      'Creating a new database file',
      'Several folders, each with its own setting for changes',
      'Making a file smaller with `VACUUM`',
      'Queries in a process of their own, so that the live demo can have SQLite too',
      'Opening an Excel file and querying it with SQL',
    ],
    know: [
      'SQLite is off until the administrator names a folder.',
      'With changes allowed, every user can change every file in the folder.',
      'Editing rows in the grid needs a table with a primary key.',
      'SQLite gives no costs or times for a plan, so there is no Explain Analyze.',
      'A query stays in its file: it can\'t open or attach another one.',
    ],
    move: { title: 'Move tables to or from SQLite', text: 'Copying out of a file always works. Copying into one needs the setting for changes. A review shows every column first.' },
    inDemo: false,
  },
  {
    id: 'mongodb',
    name: 'MongoDB and FerretDB',
    card: {
      versions: 'MongoDB 8.0, FerretDB 2.7',
      text: 'mongosh commands, with the documents in a grid. It has no SQL, so the most is still to come.',
    },
    title: 'MongoDB and FerretDB in your browser: MDB Navigator',
    description: 'What MDB Navigator does with MongoDB and FerretDB: mongosh commands, documents in a grid, autocomplete, an AI assistant, and what is still to come.',
    heading: 'MongoDB and FerretDB in your browser',
    lead: "Write the commands you know from mongosh and read the documents in a grid. FerretDB is an open-source database that understands MongoDB's commands.",
    facts: [
      { name: 'Versions', text: 'MongoDB 8.0 and FerretDB 2.7' },
      { name: 'Sign-in', text: 'User name and password, or none' },
      { name: 'In the live demo', text: 'Yes: FerretDB, read-only' },
    ],
    works: [
      {
        title: 'Write and run',
        features: [
          { name: 'Reading', text: '`find`, `aggregate`, `countDocuments`, `distinct` and more' },
          { name: 'Writing', text: 'Insert, update and delete documents, and make indexes' },
          { name: 'Autocomplete', text: 'Knows collections, fields, stages and operators' },
          { name: 'AI assistant', text: 'Writes, explains and fixes commands' },
        ],
      },
      {
        title: 'Look around',
        features: [
          { name: 'Tree', text: 'Databases and collections with their fields and indexes. On MongoDB also views with their pipeline' },
          { name: 'Documents in a grid', text: 'A column for each field. Nested parts are shown as JSON' },
          { name: 'Hints', text: 'A mistyped operator gets a suggestion, such as “Did you mean $gt?”' },
        ],
      },
      {
        title: 'Move data',
        features: [
          { name: 'Export', text: 'Results as CSV, JSON or Excel' },
          { name: 'Scripts', text: 'Commands that make, rename or drop a collection, a view or an index' },
          { name: 'Convert', text: 'A view to or from another database, with the AI assistant. FerretDB has no views' },
        ],
      },
    ],
    later: [
      'Editing documents in the grid',
      'A document view next to the table',
      'Copying between SQL tables and collections',
      'Importing CSV and Excel into a collection',
      'The query plan',
      'Server activity',
      'Addresses with `mongodb+srv`, and replica sets',
      'More commands, such as `bulkWrite`',
    ],
    know: [
      "Commands are read as data, so variables, loops and functions don't work.",
      'There is no transaction around a script: what a command has done stays done.',
      'The app connects to one server by host and port. MongoDB Atlas is not supported.',
      'Fields in the tree come from a sample of documents, so a rare one can be missing.',
    ],
    move: { title: 'Move data to or from MongoDB', text: "Collections can't be copied yet. Between the SQL databases it works today." },
    inDemo: true,
  },
];

// The overview's table. One cell for each database, in the order of DATABASES.
export const COLUMN_NAMES = ['PostgreSQL', 'MS SQL Server', 'MySQL, MariaDB', 'Oracle', 'SQLite', 'MongoDB, FerretDB'];
export const YES = 'Yes';
export const NOT_YET = 'Not yet';
const IF_ALLOWED = 'If allowed';

export const COMPARISON: readonly { feature: string; cells: string[] }[] = [
  { feature: 'Browse the tree', cells: [YES, YES, YES, YES, YES, YES] },
  { feature: 'Run queries, with results that stream in', cells: [YES, YES, YES, YES, YES, 'mongosh commands'] },
  { feature: "Scripts from the tree's menus", cells: [YES, YES, YES, YES, YES, YES] },
  { feature: 'Autocomplete', cells: [YES, YES, YES, YES, YES, YES] },
  { feature: 'AI assistant: write, explain, fix', cells: [YES, YES, YES, YES, YES, YES] },
  { feature: 'ER diagram', cells: [YES, YES, YES, YES, YES, 'No'] },
  { feature: 'Query plan', cells: [YES, YES, YES, YES, 'Explain only', NOT_YET] },
  { feature: 'Server activity', cells: [YES, YES, YES, YES, 'No server to watch', NOT_YET] },
  { feature: 'Edit data in the grid', cells: [YES, YES, YES, YES, IF_ALLOWED, NOT_YET] },
  { feature: 'Import CSV and Excel', cells: [YES, YES, YES, YES, IF_ALLOWED, NOT_YET] },
  { feature: 'Copy tables to another database', cells: [YES, YES, YES, YES, YES, NOT_YET] },
  { feature: 'Copy tables from another database', cells: [YES, YES, YES, YES, IF_ALLOWED, NOT_YET] },
  { feature: 'Convert views with AI', cells: [YES, YES, YES, YES, YES, 'MongoDB only'] },
  { feature: 'Convert procedures and functions with AI', cells: [YES, YES, YES, 'Yes, not packages', 'Has none', 'Has none'] },
  { feature: 'Scripts to create, rename and drop a database', cells: [YES, YES, YES, NOT_YET, NOT_YET, 'No'] },
  { feature: 'In the live demo', cells: [YES, YES, 'MariaDB', 'No', 'No', 'FerretDB'] },
];

# MySQL and MariaDB support

What MDBNavigator does with a MySQL or MariaDB connection, and how the work is cut into steps. This covers roadmap step **2.10** (2.10a–2.10m). Each step gets its own plan in `docs/plans/2.10x-*.md`, written just before it is built; this spec is what every plan must agree with. A plan that needs to change something here says so in its Decisions section, and the spec is changed in the same step.

Status: written and approved by the owner 2026-12-19. 2.10a (connect and tree), 2.10b (run scripts), 2.10c (errors, messages, editor), 2.10d (sample databases), 2.10e (scripts from the tree), 2.10f (autocomplete and the assistant), 2.10g (ER diagram), 2.10h (plan viewer), 2.10i (server activity), 2.10j (edit data), 2.10k (copy a table) and 2.10l (import CSV) are built; no other step is yet.

**How sure the facts are.** They come from the MySQL 8.4 and 9.7 manuals, MariaDB's documentation, and the source and documentation of MySqlConnector 3.0.0. The facts that step 2.10a needs were tried on MySQL 8.4.13 and MariaDB 11.8.10 on 2026-12-19, and corrected here where they were wrong (its [plan](../plans/2.10a-connect-tree.md) lists them). The same was done for step 2.10b on 2026-12-20 ([plan](../plans/2.10b-run-scripts.md)), and for step 2.10c the same day ([plan](../plans/2.10c-errors-messages-editor.md)), as well as for step 2.10d ([plan](../plans/2.10d-sample-databases.md)), step 2.10e ([plan](../plans/2.10e-scripts.md)), step 2.10f ([plan](../plans/2.10f-autocomplete-assistant.md)), step 2.10g ([plan](../plans/2.10g-er-diagram.md)), step 2.10h ([plan](../plans/2.10h-plan-viewer.md)), step 2.10i ([plan](../plans/2.10i-server-activity.md)), step 2.10j ([plan](../plans/2.10j-edit-data.md)), step 2.10k ([plan](../plans/2.10k-copy-table.md)) and step 2.10l ([plan](../plans/2.10l-import-csv.md)). The rest wasn't run against a real server yet. A point marked **(check)** is one the documents don't settle; the plan of its step tries it on both servers before it decides, and corrects this spec if needed.

- [Goals](#goals) and [non-goals](#non-goals)
- [Decisions](#decisions)
- [Behaviour by feature](#behaviour-by-feature)
- [Contract changes](#contract-changes)
- [Testing](#testing)
- [Steps](#steps)
- [How the steps are built](#how-the-steps-are-built)
- [Risks](#risks)
- [Later](#later)

## Goals

- **Everything MDBNavigator does for PostgreSQL also works for MySQL and MariaDB**: connect and browse, scripts, runs with limits and Stop, errors and messages, autocomplete, the assistant, the ER diagram, the plan viewer, server activity, edit data, copy a table, import CSV.
- **It feels native to someone who uses MySQL Workbench or phpMyAdmin:** names quoted with backticks, `DELIMITER` in scripts, a database where other servers have a schema.
- **One provider for both servers.** The user picks one entry and doesn't need to know which of the two it is.
- **PostgreSQL and SQL Server behaviour does not change.** Their tests pass unchanged after every step.

## Non-goals

- Sign-in with anything but a user name and password (LDAP, Kerberos, client certificates, cloud identity tokens).
- Unix sockets, named pipes and SSH tunnels. A connection is a host and a port (default 3306).
- MariaDB's Oracle mode (`sql_mode=ORACLE`), with its PL/SQL-like syntax.
- The `mysql` client's own commands (`\G`, `source`, `\.`), except `DELIMITER`.
- Events, triggers, users and replication in the tree.
- Copying between MySQL and the other server types: roadmap step 2.11, with its own spec ([as the source](copy-across-types.md#mysql-and-mariadb-as-the-source), [as the target](copy-across-types.md#mysql-and-mariadb-as-the-target)).

## Decisions

Decisions 1–4 are the owner's (2026-12-19). Decisions 5 onwards are the planner's; the owner reviews them with this spec.

### The owner's

1. **MySQL and MariaDB come before the cross-database copy and SQLite**, with the same features as the other two servers, in many small steps.
2. **Their Docker images are allowed for tests, CI and the sample databases.** Both servers are GPL-licensed, so this is a third exception to the licence rule: never part of the app's image. The NuGet packages stay permissive (decision 6).
3. **Built by agents, committed on a branch.** Each finished step is committed on `2.10-mysql`, one commit per step, never on `master` and never pushed. The owner reviews and merges.
4. **Sonnet agents write the code**, from plans a stronger model has written.

### The planner's

5. **Supported servers:** the long-term versions that still get fixes. Anything else may work but isn't tested, and the docs say so.

   | Server | Supported | Tests run against |
   |---|---|---|
   | MySQL | 8.4 and later | 8.4, the oldest supported |
   | MariaDB | 11.4 and later | 11.8 |

   MySQL 8.0 has had no fixes since April 2026, but many servers still run it. It is expected to work except for the plan viewer (Explain and Explain Analyze), which needs MySQL 8.3 or later and says so.

6. **Driver: [MySqlConnector](https://mysqlconnector.net) 3.0.0 (MIT), with Dapper for catalog reads.** On .NET 10 it brings only two Microsoft packages the app already has. Not Oracle's MySql.Data, which is GPL with an exception.

7. **One `ServerType`, `MySQL`,** with the API name `MySQL`. The connect dialog shows "MySQL / MariaDB". After connecting, the provider reads the server's version text and knows which of the two it is and how old. Everything that differs asks one small class, `MySqlServerInfo`, and nothing else compares versions.

8. **A database is the schema.** MySQL has no schemas inside a database; the two words mean the same there.
   - In the API, the schema of every object is the database's name, so no contract changes.
   - The UI hides it: the tree shows `film`, not `sakila.film`, and the diagram's filter and the copy and import dialogs show no schema choice. A dialect value, `hasSchemas`, says so.
   - Generated scripts name objects without the database, so they work in the tab's own database.

9. **The connection string.** The security settings are set explicitly, though most are the driver's defaults, so a later default can't change them:

   | Setting | Value | Why |
   |---|---|---|
   | `Server` | all addresses from `IConnectionGuard`, with `LoadBalance` `FailOver` | The driver tries them in order, as PostgreSQL's provider does: the next one only when the network connection failed. |
   | `ServerRedirectionMode` | `Disabled` | A server may answer a login with "go to this other server". Following that would get around the guard. |
   | `AllowLoadLocalInfile` | `false` | With it on, a hostile server can ask the client for any file the app can read. |
   | `AllowPublicKeyRetrieval` | `false` | With it on, someone in between can get the password in plain text. |
   | `AllowUserVariables` | `true` | Scripts use `@name` variables. |
   | `AllowZeroDateTime` | `true` | MySQL can store `0000-00-00`, which .NET's dates can't hold. |
   | `TreatTinyAsBoolean` | `false` | `tinyint(1)` holds any number from -128 to 127. |
   | `GuidFormat` | `None` | A `char(36)` is text. |
   | `UseAffectedRows` | `false` | An update that finds its row counts 1, even if the values were the same. Edit Data relies on it. |
   | `ConnectionReset` | `true` | A pooled connection starts clean, except for a role set with `SET ROLE` and a `USE` the driver wasn't told about. So a connection that ran a script is closed, not pooled. |
   | `ServerSPN` | `MySQL/none.invalid` | On Windows, a false server can ask for a Windows sign-in, and the driver would use the account the app runs as. A target name that can't exist normally makes that fail first. It doesn't rule it out (`docs/security.md`). |
   | `ApplicationName` | `MDBNavigator` | |

   - Because redirects are never followed, the guard's `Public` mode **allows** MySQL. SQL Server is refused there, because its driver follows them. Tried with a MariaDB server that redirects: the driver didn't contact the other address.

10. **Encryption uses PostgreSQL's three modes** (`prefer`, `require`, `verify-full`), because they mean the same thing here. The connect dialog labels them with MySQL's own names: "SSL mode" with `PREFERRED`, `REQUIRED` and `VERIFY_IDENTITY`. The default is `prefer`. `VERIFY_CA` is left out, for the reason 2.9 gives for `verify-ca`.
    - The app connects by address, and the driver has no setting for another certificate name. So the provider checks the certificate itself, in the driver's callback: the chain must be valid, and the certificate must be for the host name the user typed.
    - The driver's own `VerifyFull` is never used, also not in addition. It accepts an untrusted certificate for another name when the server proves that it knows the password's hash, which MariaDB does since 11.4. The mode is `Required`, and the callback decides.
    - The driver's pool doesn't know which name was checked. So each combination of connection string, name and check gets its own `MySqlDataSource`, as `PostgresDataSources` does.
    - The server isn't told the host name (SNI), so a hosting service that picks the database by it won't work.

11. **Scripts split at `;`, and `DELIMITER` works as in Workbench.** The server takes one statement at a time, and a procedure's body has semicolons in it.
    - A line `DELIMITER $$` changes the separator for what follows. The line itself is never sent.
    - A procedure typed without it is cut at its first `;`, as in Workbench. When a statement that begins with `CREATE PROCEDURE`, `FUNCTION`, `TRIGGER`, `EVENT` or MariaDB's `PACKAGE` (also with `OR REPLACE` and a `DEFINER`) was cut at its `;`, the message adds a hint about `DELIMITER`.
    - Scripts made by the tree contain the `DELIMITER` lines they need.

12. **No bulk copy.** The driver's `MySqlBulkCopy` needs `AllowLoadLocalInfile` (decision 9), and MySQL has that switched off on the server by default too. Copy and import use `INSERT` with many rows per statement, kept under the server's `max_allowed_packet`. It's slower, but safe, and works everywhere: a million rows of `demo.measurements` take about 14 seconds into MySQL and 10 into MariaDB (2.10k).

13. **New tables are filled under a temporary name.** MySQL commits whenever a table is created, so `CREATE TABLE` can't be rolled back, and "nothing is written unless everything is" needs another way:
    1. check, before anything is made, that the name is free and the user may do all of the following: a `RENAME TABLE` of a table that doesn't exist needs the same rights and changes nothing;
    2. create the table as `_mdbnavigator_<random>`;
    3. insert the rows, each statement saved by itself: nobody uses the table yet, dropping it undoes everything at once where a rollback takes seconds, and a server that limits a transaction's size takes a big table too;
    4. rename it to its real name, which fails if that name has been taken meanwhile.

    On an error or Stop, the temporary table is dropped; if the connection is lost, over a new one. Only when that fails too it stays behind, and the message names it. When the answer to the rename doesn't come, the same `DROP` settles it: if the temporary name is gone, the table has its real one. That holds only without an answer: when the server refused the rename, a missing table means that somebody else took it away, and the message says so. The drop over a new connection is done only on the same server, because there can be several behind one address: host name, port, `server_id`, and MySQL's `server_uuid` or MariaDB's `server_uid` must be the same.

14. **Writing needs a transactional table.** MyISAM, Aria and MEMORY tables can't roll back; the server's own list of engines (`information_schema.ENGINES`) says which can. Edit Data shows them read-only with the reason, and copy and import refuse them as an existing target.

15. **Reads that must not change anything run in `START TRANSACTION READ ONLY`:** the plan viewer and Edit Data's filter. All could call a function that writes, plain Explain too (both servers evaluate some subqueries and functions while they plan). A read-only transaction refuses that, on tables without transactions too, and a sequence's `NEXTVAL` (measured on both, [2.10h plan](../plans/2.10h-plan-viewer.md)); not what isn't a table's data, such as a file a function writes or its `SET GLOBAL`. Explain of a change can't be read in one; it gets an ordinary transaction that is rolled back, where the sequence values it takes stay used (2.10h).

16. **Writes use strict mode.** Without it, MySQL cuts a text that is too long and stores it with only a warning. The provider adds `STRICT_ALL_TABLES` to the session before Edit Data, copy and import, and treats any warning from an `INSERT` as a failure in copy and import. It also takes two modes out of that session. `NO_BACKSLASH_ESCAPES`: with the settings the app uses, the driver writes text parameters with backslash escapes in every mode, and the server would store the backslashes (measured with MySqlConnector 3.0.0, 2.10j). And MariaDB's `EMPTY_STRING_IS_NULL`, which would save an empty text as NULL. Scripts the user runs keep the server's own mode.

17. **Each feature is declared in the step that builds it**, as for SQL Server, so the UI never offers a half-built one.

## Behaviour by feature

Where nothing is said, MySQL behaves as PostgreSQL does in `docs/api.md`.

### Connect and tree (2.10a)

- **Connect dialog:** "MySQL / MariaDB", port 3306. The default database may be empty: MySQL allows a connection without one, and the database list works there.
- **A server without TLS** and an account that uses MySQL's default sign-in (`caching_sha2_password`) can't connect, because the password would not be protected (decision 9). The message says to switch TLS on. It can still work in two cases: on a loopback address, where the driver fetches the server's key in spite of the setting, and while the server has the account in its cache.
- **MariaDB accounts that use `ed25519`, `parsec` or `gssapi`** can't connect. The driver has the first two in a separate package; `gssapi` would sign in with the account the app runs as, not the user's (decision 9, `ServerSPN`). The message says that the sign-in method isn't supported.
- **Databases:** those the user may see, by name; MySQL keeps no reliable creation date to sort by. `information_schema`, `performance_schema`, `mysql` and `sys` come last.
- **Tables, views, procedures, functions:** from `information_schema`. MariaDB's sequences are left out. A user with only `SELECT` sees no procedures or functions.
- **Table definition:** columns with the full type as the server writes it (`int unsigned`, `enum('a','b')`), indexes, and primary key, foreign key, unique and check constraints.
  - A unique index and a unique constraint are the same thing on both servers, and are shown as a constraint.
  - MariaDB shows a `json` column as `longtext` with a check constraint of the column's name.
  - MariaDB's `TABLE_CONSTRAINTS` is empty for a user with only `SELECT`, so its constraints are read from `KEY_COLUMN_USAGE` and `CHECK_CONSTRAINTS`.
- **A server's `sql_select_limit`** (global, or set by `init_connect`) must cut nothing that the app reads: a limit of 1 once left only the first column of a key, and Edit Data deleted another row. So each connection reads its session's value as it opens and sets no limit (one more round trip), and sets none again after a run's reset. A script and a plan get the value back, in the round trip that reads `sql_mode`, and behave as in any client. The run's second connections ask with `LIMIT 1`. The driver's reset of a connection from the pool loses what `init_connect` set.

### Running scripts (2.10b)

- **The splitter** knows `'…'` and `"…"` strings with doubled quotes and backslash escapes, backtick names, and the comments `-- ` (a blank must follow), `#` and `/* */`. Executable comments (`/*! … */`, on MariaDB also `/*M! … */`) are sent, not dropped, and never split inside.
  - The server's `sql_mode` changes two rules: `NO_BACKSLASH_ESCAPES` and `ANSI_QUOTES`. It is read once, before the split, so a `SET sql_mode` inside the script doesn't affect how that script is split.
- **Each statement commits on its own** unless the script opens a transaction. One still open at the end is rolled back. Statements like `CREATE TABLE` commit it earlier; the docs say so.
- **Result sets:** a `CALL` can return several, and each gets its tab.
- **Stop** sends `KILL QUERY` over a second connection to the same address; the driver does this, with our certificate check.
  - The server refuses it while a procedure or a function of another owner runs (`SQL SECURITY DEFINER`, the default), and it refuses `KILL` there too. A procedure can also go on after it, when it handles errors itself or sleeps in a loop.
  - **If the statement hasn't ended after 1.5 seconds, the app ends the run's own session with `KILL`** (the owner's decision, 2026-12-20), and tries again while the server refuses that too: a query that calls another user's function usually ends within a few seconds, because a try lands between two calls. This also applies to the time limit and the run's total row limit, which stop a run in the same way, but never to the row limit of a result set, where the script goes on. It needs no right beyond the user's own, and the user sees the same as after `KILL QUERY`. An open transaction is rolled back; what was committed stays, and in tables without transactions also the rows already written.
  - The `KILL` is sent only over a connection that sees the run's session (its number, client address and port, and the server's name, port and id). A host can have several servers, and on another one the same number may be somebody else's session. The view lookup at the row limit asks the same first.
  - If the statement hasn't ended 10 seconds after Stop, as with what spends nearly all its time inside another user's function or procedure, or an account that may open only one connection, the app gives the connection up: the run ends, and the run's message says that the server may go on with the statement. The driver can't close a connection in the middle of a statement, so the app closes it when the server is done.
- **At the row limit** a plain query is stopped with `KILL QUERY` only. One that could change something is read to its end instead, because stopping would undo it: a `CALL`, or a `SELECT` that calls one of the database's own functions or reads a view, which can call one. So is everything the app isn't sure about: a function counts as the server's own only when it is on the app's list of built-in ones. InnoDB undoes such changes without a word. The [2.10b plan](../plans/2.10b-run-scripts.md) sets out how these are recognised; when that isn't possible, the rest is read.
- **The time limit** is measured over the whole run by the app's own token. The driver's command timeout starts again at every read, so it isn't enough alone.

**Cell values.** They live in `MySqlCellValue`, with unit tests, next to the other two.

| Type | JSON | Category |
|---|---|---|
| `tinyint` to `int`, signed or not; `year` | number | Number |
| `bigint`, `decimal` | string | Number |
| `float`, `double` | number. The server sends a `float` with at most six digits. | Number |
| `bit(n)` | string, the value in decimal | Number |
| `date` | `2026-01-22`, also `0000-00-00` | DateTime |
| `datetime`, `timestamp` | `2026-01-22 15:19:01.785`, also the zero date. A `timestamp` is in the session's time zone, as everywhere in MySQL. | DateTime |
| `time` | `-838:59:59` to `838:59:59` | DateTime |
| `char`, `varchar`, `text` types, `enum`, `set` | string | Text |
| `json` | string. MariaDB stores `json` as `longtext` and sends it as that, so there it is Text. | Json |
| `uuid`, `inet4`, `inet6` (MariaDB) | string. They arrive as `char`. | Text |
| `binary`, `varbinary`, `blob` types, the spatial types | `0x0A1B…`, as MySQL writes it | Binary |
| `vector` | MySQL (9.0 and later): its numbers as a JSON array; MariaDB: its bytes, `0x…` | MySQL: Other; MariaDB: Binary |

### Errors, messages, editor (2.10c)

- **The message** is `Error 1146 (42S02): Table 'sakila.x' doesn't exist`, as the `mysql` client writes it.
- **The place:** only a syntax error (1064) names one: "near '…' at line 3". The text is everything from the word at fault to the end of the statement (cut at 80 bytes), so the describer looks for it there. The line isn't used, because MariaDB doesn't count line breaks inside quotes. No certain place, no mark; never one for `PREPARE`, `EXECUTE` and `CALL`, whose errors can be about other text.
- **A statement over `max_allowed_packet`** isn't sent: the runner refuses it with error 2020 (HY000), the number the `mysql` client gives when it refuses a packet itself. Sent, the server stops reading it, and a way that keeps the connection open (WSL's relay for Docker Desktop's ports) leaves the driver's write waiting, which no driver timeout covers.
- **Classification for the demo:** the lists are in `MySqlErrorDescriber`, with a test per number. 1370 (a function or procedure) isn't counted, because a mistyped name gives it too.
- **Messages:** MySQL sends warnings only when asked. After a statement without rows the driver knows whether there are any, and asks; after a result set the app asks itself. They appear in the Messages tab with the server's level (Note, Warning, Error). Asking changes `ROW_COUNT()`, so the app doesn't ask when the next statement may read it.
- **The editor** uses the `mysql` language of `monaco-sql-languages`, which the UI already has for PostgreSQL. Its error marks stay off, as PostgreSQL's are. Its colours are corrected in four places (escaped quotes, `5--1`, executable comments, `DELIMITER`).

### Sample database (2.10d)

- `sample-db-mysql`: MySQL 8.4 with Sakila in the database `sakila`, and a million rows in `demo.measurements`, the same as the others'. `sample-db-mariadb`: the same on MariaDB 11.8. Both are built from `docker/sample-db-mysql`.
- Sakila comes from [jOOQ/sakila](https://github.com/jOOQ/sakila), folder `mysql-sakila-db`, commit `1ca8d3f`, checked by SHA-256. Both servers load it unchanged. The commit 2.8 uses loads on neither: its data file gives the two columns of a foreign key different types.
- Both images run the script in `/docker-entrypoint-initdb.d` at the first start, so no loader service is needed. It loads everything as the user `sample`, who therefore owns the views and routines, may read their text and can stop them.
- MySQL runs without its binary log. With it, only an administrator could create functions and triggers.
- The big table gets its name last, and the health check looks for that name. So a server is healthy only when all the data is there. After an interrupted first start it stays unhealthy, or restarts in a loop, until its volume is removed; the README says how.
- Two Compose profiles, `mysql` and `mariadb`, with ports 3306 and 3307 on `127.0.0.1`. A plain `docker compose up` starts neither.

### Scripts from the tree (2.10e)

| Script | Form |
|---|---|
| Select top 100 | ``SELECT * FROM `film` LIMIT 100;`` |
| Create script of a table, view, procedure or function | The server's own `SHOW CREATE …`, with `DELIMITER` lines around a procedure or function |
| New table | ``CREATE TABLE `MyTable` (`Id` int NOT NULL AUTO_INCREMENT, PRIMARY KEY (`Id`));`` |
| Insert | All columns except generated ones, with `DEFAULT` for each |
| New procedure, function, view | Short templates, with `DELIMITER` |

- Names have no database in front, and a request for another schema than the open database is refused. The server itself writes a database where a view or a foreign key uses another one.
- The script keeps the `DEFINER`. When that is another user, a comment says that only an administrator may run it.
- Views are `CREATE OR REPLACE`, and so are procedures and functions on MariaDB. MySQL has none for those: the script starts with a commented-out `DROP PROCEDURE IF EXISTS` or `DROP FUNCTION IF EXISTS`.
- The delimiter is `$$`, or the first of `$1$`, `$2$`, … that isn't in the text.
- A routine's text is written for the `sql_mode` it was made with, a table's or view's always for backslash escapes. A routine's script always sets its mode and puts the old one back, as `mysqldump` does: it may run on a server with another mode, where the routine would behave differently. A mode word that server doesn't know (MariaDB's `NO_AUTO_CREATE_USER` on MySQL 8.4) gives error 1231 at the `SET` line. A table's or view's script sets a mode only when the session's differs, or the text has a quote after a backslash. Such a text also stands between `DELIMITER` lines, so it stays whole on a server with another mode.
- `SHOW CREATE TABLE` and `SHOW CREATE VIEW` leave out parts when the session's mode has `ANSI`, `ORACLE` (MariaDB) or one of `NO_FIELD_OPTIONS`, `NO_TABLE_OPTIONS` and `NO_KEY_OPTIONS`: a view's `ALGORITHM`, `DEFINER` and `SQL SECURITY`, a table's `ENGINE`, `AUTO_INCREMENT`, character set, `ROW_FORMAT` and `COMMENT`, on MariaDB a column's `AUTO_INCREMENT`. The app reads them with an empty mode and puts the session's back, also after an error. Routines are written as made and stay complete.
- A text whose strings end elsewhere by the session's mode than by its own is returned as a comment that says so, and so is one the app's own splitter would cut elsewhere than the server. Otherwise a value in a view or routine could run as SQL.
- A user without the right to see a definition gets a comment that names the missing privilege. For a routine the server returns NULL, for a table or view error 1142. On MySQL even all privileges on a database don't show another user's routines. With few rights a missing table or view gives the same comment, not a 404, because the server answers 1142 for both.
- A table's script names its triggers in a comment, in SQL Server's words (``-- The table has more than this script makes: triggers `a`, `b`.``), but doesn't make them. The server lists triggers only to a user with the `TRIGGER` privilege; for others the line is missing. Privileges are not in the scripts.

### Autocomplete and the assistant (2.10f)

- The `mysql` parser of `monaco-sql-languages` gives the cursor's context. A MySQL twin of PostgreSQL's completion service makes the list from it, with the same list-making code, backtick quoting and both servers' reserved words. The parser reads the text with `DELIMITER` lines and an unclosed backtick blanked; where it says nothing (`CALL`, an `INSERT`'s columns) the text is read instead.
- `searchPath` holds only the connected database, and no other database's names are loaded. `caseSensitive` is true when the server's `lower_case_table_names` is 0; it decides how tables, views, aliases and databases compare. Columns and routines never differ by case.
- The assistant's prompt names the actual server: "MySQL 8.4" or "MariaDB 11.8". For that, `IDatabaseClient` gains `ProductName`; PostgreSQL's and SQL Server's give "PostgreSQL" and "Microsoft SQL Server", which their prompts don't read.

### ER diagram (2.10g)

- Tables and foreign keys from `information_schema`, in one round trip, with the same caps (200 tables, 20,000 columns, whole tables only). The tables are those the tree lists: `BASE TABLE`, and MariaDB's `SYSTEM VERSIONED`; no views, no sequences. Every table's schema is the open database, `DATABASE()`.
- Types are `COLUMN_TYPE`, as the tree shows them. The primary key is the key named `PRIMARY` in `KEY_COLUMN_USAGE`, not `COLUMN_KEY`, which says `PRI` of a unique `NOT NULL` column of a table without one.
- MariaDB's `information_schema` compares names without case and accents, also with `lower_case_table_names` 0: the reads join by the name and its bytes, and whether a key points into the open database is decided in the app, exactly with `lower_case_table_names` 0 and without case otherwise.
- Keys to a table in another database are left out, and so are keys to a table that isn't drawn or doesn't exist (made with `foreign_key_checks` off) and keys with a column the user may not see. MySQL lists the visible part of a key over several columns to a user who may see only some of them, MariaDB nothing, and MariaDB lists no key at all of a table on which the user has rights on some columns only; the diagram draws what the server lists, as the app can't tell such a part from a whole key.
- A table the user may see but none of its columns (a right such as `TRIGGER` on the table alone) is drawn without columns and counts towards the caps: the table names are read on their own, as a `LEFT JOIN` of `COLUMNS` makes MariaDB read every database's columns.
- MyISAM, Aria and MEMORY tables have no keys: the servers accept the clause and keep nothing.

### Plan viewer (2.10h)

The two servers give different JSON, and neither is PostgreSQL's. The plan column's type names the format, as it does today: `mysql-json` and `mariadb-json`, each with its own small parser into the shared plan model.

| | MySQL | MariaDB |
|---|---|---|
| Explain | `EXPLAIN FORMAT=JSON` | `EXPLAIN FORMAT=JSON` |
| Explain Analyze | `EXPLAIN ANALYZE FORMAT=JSON` | `ANALYZE FORMAT=JSON` |
| Before it, in one round trip | `SET SESSION explain_json_format_version = 2; START TRANSACTION READ ONLY` | `START TRANSACTION READ ONLY` |

- MySQL 8.4 uses version 1 of its JSON by default and 9.5 and later version 2. Setting version 2 for the session gives one format to read, and Analyze needs it. MySQL before 8.3 doesn't have it: the plan viewer refuses there and names the version.
- **Explain Analyze takes only queries** (`SELECT`, `WITH`, `TABLE`, `VALUES`), and not with `INTO OUTFILE` or `INTO DUMPFILE`. MySQL can't analyze most changes, and MariaDB really runs them. It runs in a read-only transaction (decision 15).
- Explain also takes `INSERT`, `UPDATE`, `DELETE` and `REPLACE`. Both servers can run a function while they only plan, so a query is explained in a read-only transaction too. A change, or a query with `UPDATE` or `DELETE` in it (`FOR UPDATE`), can't be explained in one: it gets an ordinary transaction, rolled back by the run's reset; what a function writes to a table without transactions then stays, and the sequence values it takes stay used. Neither transaction stops what isn't a table's data: a file a function writes, or its `SET GLOBAL`.
- MySQL has no plan in this JSON for a single-table `UPDATE` or `DELETE` (`<not executable by iterator executor>`); the run says to use `EXPLAIN FORMAT=TRADITIONAL`.
- One statement only, without executable comments; the [2.10h plan](../plans/2.10h-plan-viewer.md) has the rules.

### Server activity (2.10i)

| | MySQL | MariaDB |
|---|---|---|
| Sessions | `performance_schema.processlist`; `information_schema.PROCESSLIST` when `performance_schema` is off | `information_schema.PROCESSLIST` |
| Transactions | `information_schema.INNODB_TRX` | the same |
| Who waits for whom | `performance_schema.data_lock_waits` | `information_schema.INNODB_LOCK_WAITS` |
| Locks | `performance_schema.data_locks` and `metadata_locks` | `information_schema.INNODB_LOCKS` |
| Program name | `performance_schema.session_connect_attrs` | none while `performance_schema` is off, the default |
| Table sizes | `information_schema.TABLES` | the same |

- **Both Cancel and End session work:** `KILL QUERY n` and `KILL n`, both with the `sessionKey` from the list. Session numbers grow while the server runs, but start again after a restart, and one address can lead to several servers. The key is made from the number, user and client address and the server's name, port and id, and the app checks it on the same connection right before the `KILL`.
- Without the `PROCESS` privilege a user sees only their own sessions, and no transactions; `missingPermission` is `PROCESS`, and the list still shows the user's own. MySQL checks the privilege only when it has a session to look up, so the app reads `INNODB_TRX` on its own first. MySQL's locks, and who waits for whom, also need `SELECT` on `performance_schema`.
- MariaDB lists a lock only while someone waits for it (`onlyWaitedFor`). The Locks tab says so.
- MySQL also lists metadata locks: what an `ALTER` waits for behind an open transaction, and every query behind it. Only InnoDB's row lock waits name the session in the way.
- Row counts are estimates. MySQL keeps sizes for up to a day, so the session sets `information_schema_stats_expiry = 0` first. MariaDB opens every table to measure it, and would wait for one that another session is making: it sets `lock_wait_timeout = 0`, and counts such tables in `lockedTables`.
- Ending a session rolls its transaction back, which takes as long as the changes did; it is listed as `rolling back` meanwhile (on MySQL only while `performance_schema` is on).
- The [2.10i plan](../plans/2.10i-server-activity.md) has what was measured.

### Edit data (2.10j)

- **Read-only tables:** without a primary key, or not transactional (decision 14); also when a key column is hidden from the user or can't be compared by its text. MariaDB doesn't tell a user with rights on single columns only that there is a key, so such a table looks as if it had none.
- **Read-only rows:** while one of the loaded rows has a key that can't be written back (longer than what is shown, or with a character that doesn't survive the way to UTF-8 and back), with the reason.
- **Read-only columns:** generated ones, binary and spatial types, `vector`. The auto-increment column can be edited, as MySQL allows; left empty in a new row, the server fills it, and a typed 0 is saved as 0.
- **Values** are shown as in the result grid, with two differences. A `float` has all its digits, not the six the server sends. A `timestamp` is in UTC, and its column says so: in a zone with daylight saving time two moments have the same local text.
- **Time zone:** Apply and the review script leave the session's time zone alone, so that `NOW()` and `CURRENT_TIMESTAMP` in a `datetime` default, in `ON UPDATE` or in a trigger give the local time they give every other client. Only a statement that writes or compares a `timestamp` value runs with `time_zone = '+00:00'`; the zone is switched only where the next statement needs the other one. Apply doesn't put it back before the `COMMIT`, at which nothing of the user's runs, and the pool resets the session. In a statement in UTC `NOW()` and `CURRENT_TIMESTAMP` are UTC, so a `datetime` that the statement fills that way (default, `ON UPDATE`, trigger) holds UTC, and so does a timestamp that a trigger or a stored generated column turns into a `datetime`. A `'…+00:00'` literal instead of the setting wouldn't do: in the hour that comes twice it matches two rows.
- **A value the server would change without an error is refused** before anything runs: decimal places, digits of a second or of a float that the column doesn't keep, a time in a `date`, a two-digit year, an enum or set member in other letters or by its number, blanks at the end of a `char`, white space at the end that is too much for a text, a decimal of more than 65 digits, and in MySQL's `json` a number that is neither a whole number of 64 bits nor exactly a double, or two members with the same name. One limit remains: MySQL's own JSON parser can move the last digit of a double with 16 or 17 digits.
- **NULL** for a column that doesn't allow it is refused too: MariaDB saves the current time for it in a `timestamp`, and both servers give an inserted row the next number of an auto-increment column. A column that an insert leaves out is the server's to fill.
- **A `json` change from 1 to 1.0** (or 0.0 to -0.0) is refused on MySQL when nothing else in the row changes: the two are equal to MySQL, so it would skip the write and report no error. MariaDB's `json` is a text and has neither problem.
- **The filter** runs in a read-only transaction with a time limit of 45 seconds, and in UTC, so that a timestamp in it means what the grid shows. That goes for all of it: `NOW()` and `CURDATE()` give the UTC time and date there. Refused are one with a `;` outside strings and comments, with brackets, quotes or comments that don't close, with an executable comment or with a `DELIMITER` line.
- **The concurrency check** compares numbers and dates by their type and texts byte by byte in the column's character set, so `a` and `A` differ whatever the collation says. A date that the calendar doesn't have (a zero part, or `2026-02-31` stored with `ALLOW_INVALID_DATES`) is compared by its text, because comparing it as a date is an error in strict mode. A `double(M,D)` is compared as the text the server sends for it, read back as a double: the server can store another double than the one that the shown text reads as (1.61 as 1.6099999999999999).
- Two uuids or addresses count as one key, for an update that takes another row's key, however they are written (`uuid` without hyphens and in small letters; `inet4` and `inet6` parsed).
- **Apply** is one transaction of at most 45 seconds. A trigger can't commit in MySQL, so `mayBeSaved` is true only when the commit isn't confirmed: the connection was lost, the server ended the session, or no answer came within 5 seconds (7 with the driver's own 2). What a trigger wrote to a table that can't roll back stays after a failed apply; the server warns of it (1196), and the message says so.
- **The review script** uses the same statements with literals, between `START TRANSACTION` and `COMMIT`. Its texts have no backslash or control character inside quotes, so it means the same in every `sql_mode`. Plain MySQL scripts can't stop on a wrong row count, so a comment says that Apply checks this and the script doesn't. The time zone is switched in the same places as in Apply, and put back after the last statement in UTC. The session's own is kept in a user variable, which is only taken when it is empty and emptied at the end: run again in one session after it stopped in a statement in UTC, the script still knows the zone.
- The [2.10j plan](../plans/2.10j-edit-data.md) has what was measured.

Known limits:

- `-0` loses its sign (MariaDB's `double` and `float`, MySQL's `json`).
- In a MySQL `json` that holds a DECIMAL, a change from `1.10` to `1.1` isn't saved.
- `0000-00-00 10:00:00` is shown with the time `00:00:00`, because of the driver, and an update of it is refused as changed.
- An `enum` member with a character outside the basic plane can't be typed: the catalog gives `?` for it.
- `cp932` stores U+6661 as U+6659.
- A `double(M,D)` in the primary key is compared by its text, so an update or delete of such a table can't use that index and reads, and locks, more rows.

### Copy a table (2.10k)

- Between any two databases on MySQL or MariaDB servers, also from one to the other.
- **Create** copies columns, types, defaults, auto-increment, generated columns and the primary key, by the steps in decision 13. The definition is read from `SHOW CREATE TABLE` as well, because the catalog doesn't give every expression as SQL. A collation the target doesn't have becomes its character set's default, with a note: MySQL has no `uca1400` collations; MariaDB 11.8 does have `utf8mb4_0900_ai_ci`, but not each language's. A type or character set it doesn't have is refused by name. A stored generated column is computed by the new table itself, in UTC; where the result may depend on the time zone (anything to do with dates or times in its type, its expression or the columns it uses) a note says so. A generated column with a `?` inside a text is refused, because the servers may show an emoji that way (MySQL also the letters of a `_binary` text). Between MySQL and MariaDB a note says that the target computes the generated columns itself, and that the two can compute some expressions differently. What the new table doesn't get is named: indexes, unique constraints, foreign keys, checks, triggers, partitions, history. It always uses InnoDB.
- **Append** matches columns by name without case, in one transaction, into a transactional table only. Each pair of types must keep every value or give an error or a warning when it can't; the others are refused before the first row. Many changes give neither, in strict mode too: a `char` loses blanks, a `datetime(3)` cuts `datetime(6)`, a `float` rounds a `double`, seven character sets have codes that a conversion mixes up, and MariaDB makes a NULL in a `timestamp NOT NULL` the current time. The session checks foreign keys, unique keys and MariaDB's `CHECK` constraints, also on a server that has them off by default. Any warning refuses the copy, but a note that a column the server computes was cut or rounded (below). Triggers run and are named; MySQL hides them from a user without the privilege `TRIGGER`, and then a note says that there may be some; with `partial_revokes` on, the privilege on all databases is no proof, and a grant's database name counts exactly (`_` and `%` are ordinary characters). A trigger may also write to a table that can't roll back: when the server reports that as it undoes the copy, the message says so; when nobody sees the undoing (a lost connection, a statement or rollback that takes too long, a refused `COMMIT`, a transaction that the server ended itself, MariaDB's error 1020 included) and the target has, or may have, triggers, the copy ends as `OutcomeUnknown` and says that they may have written there.
- **Virtual generated columns are read as the source's users see them.** Too much can depend on a session's time zone to list it (`from_unixtime`, a text with an offset, `%Z`, `@@time_zone`, the current date), and on its `sql_mode`, so the rows are read in the zone and mode that the source server gives a new session, only without `PAD_CHAR_TO_FULL_LENGTH`. The definition is still read with an empty mode and in UTC. Both servers settle parts of a virtual column (an unsigned subtraction; MySQL also `str_to_date`'s zero dates) when they open the table, so an append first opens it in the row mode (MySQL then refuses what it can't parse in it: `NO_BACKSLASH_ESCAPES`). A table that another session left open in the server can still decide the result. A virtual `timestamp` column goes through the server's local time, so in the hour that comes twice it can be the earlier moment, with the same text.
- **The list of warnings must not overflow:** MySQL warns of the names of old character sets (`macroman`, `dec8`, `hp8`, `macce`, `ucs2`) at each value and lists 1,024 warnings, so a statement has fewer such values, and a full list stops the copy.
- **Values travel in forms that keep them:** texts as the bytes of their own character set, enums, sets and bits by their number, doubles with 17 digits, dates as text with `ALLOW_INVALID_DATES` and without `NO_ZERO_DATE`. An enum value that isn't a member (number 0) is refused: strict mode doesn't take it again. A value longer than the source's `max_allowed_packet` would arrive as NULL (MariaDB) or, a `json`, as an empty text (MySQL), and is refused too. The catalogs show `?` instead of an emoji in an enum's members, a default or an expression, and a note says so.
- **An enum or set of the character set `binary`** has bytes for members. MySQL's catalog gives it no character set, and writes a member that is no text as `x'ff'`; MariaDB writes `?`. So a new table states `CHARACTER SET binary`, and into an existing one such a column goes only if the type is the very same and the other side is `binary`, `utf8mb4` or `utf8mb3`.
- **Generated columns round:** `decimal(10,2)` as `price * qty` with four places, or a date from a datetime, gives a note for every row, which the target only repeats from the source. Such a note (1265 or 1292) is let go when the server's words end with a column that the server computes and the copy doesn't write: a generated one, or one with an expression as its default; the sessions set `lc_messages = 'en_US'` so the words are known. Every note has to be seen: the session's `max_error_count` is raised to 65,535, which MySQL allows only with a privilege, and a statement never has more rows than the list takes notes (200,000 rows took 3 to 5 seconds with 1,024). A name alone is not enough with triggers on the target, or with a quote in a column's name.
- **Texts in expressions between the two:** MariaDB 11.8 reads a text with a character set before it (as MySQL writes every text) wrongly in a generated column (`é` as `xC3xA9`, a backslash is lost, `\'` isn't read at all), and shows such a text wrongly in its own `SHOW CREATE TABLE`. From MySQL the character set is taken off and a quote written `''`; from MariaDB only plain texts are taken.
- **What a server is set to** must not change a copy: its sessions set `sql_select_limit` to no limit (a global limit silently cut rows, and columns from the catalog queries), `sql_quote_show_create` to 1, and no statement time limit (`max_execution_time`, `max_statement_time`). The columns of `SHOW CREATE TABLE` must all be in `information_schema`, or the copy is refused. A `NULL` from a `NOT NULL` column is refused. MariaDB's global `system_versioning_asof` does decide which rows of a system-versioned table a copy sees, as for every other session.
- **Timestamps** are read from the source as `UNIX_TIMESTAMP` (exact to the microsecond on both, also in the hour that comes twice) and written as UTC. A session that appends some runs in UTC, because in a zone with summer time an hour of autumn can't be written otherwise. `datetime DEFAULT CURRENT_TIMESTAMP` columns that the copy doesn't fill get the local time all the same; for triggers and other defaults a note says that they saw UTC.
- **The source** is read in a consistent snapshot, which keeps nobody from writing. A MyISAM or Aria table isn't in the snapshot, but the server lets nobody change it while the one `SELECT` reads it. An `ALTER TABLE` of the source waits for the copy's end, and whoever opens the table after it waits behind it.
- The session sets `NO_AUTO_VALUE_ON_ZERO`, or a stored 0 in an auto-increment column would become a new number.
- **A table can't be copied into itself**, through another connection either: a named lock shows whether two connections are on one server. In a Galera cluster, which has no such locks across servers, two of its servers count as two.
- Names have at most 64 characters, and none outside the basic plane: MySQL would write `?` for an emoji without a word.
- A row of more than 32 MB, or than either server's `max_allowed_packet`, is refused, because the app holds a row several times over while it is on its way. With rows close to that limit the app used up to 350 MB of managed memory for one copy and 600 MB for two at once, the most that run (`MaxConcurrentCopies`); two still finished with 384 MB for the whole process. Ordinary rows need 30 to 60 MB.
- The [2.10k plan](../plans/2.10k-copy-table.md) has what was measured.

### Import CSV (2.10l)

| Import type | Column type |
|---|---|
| Text | `longtext` |
| Integer, BigInt | `int`, `bigint` |
| Numeric | `decimal(38,10)`, or wider when a value needs it, up to `decimal(65,30)`: the table is changed while it still has its temporary name |
| Boolean | `boolean`, which MySQL makes `tinyint(1)`; the app turns `true`, `yes`, `t` and so on into 1 and 0 |
| Date, Timestamp | `date`, `datetime(6)` |
| TimestampTz | `datetime(6)`, converted to UTC; the list says "datetime (UTC)". MySQL has no type that keeps an offset, and `timestamp` ends in 2038. |
| Uuid | `char(36)` |
| Jsonb | `json` |

- New tables follow decision 13; existing ones get all rows in one transaction. The target's side is the table copy's (`MySqlTableFill`), and so is the writer.
- **Every value passes Edit Data's rules** (`MySqlEditValue`) before it is sent, for new and existing tables, so what the servers would change silently is refused with its line and column. What only the server knows (whether a character set keeps a character, whether MySQL's `json` keeps a number) is asked of the server for the values in question.
- **A text without an offset is UTC** for a `timestamp` column and for "datetime (UTC)", as in Edit Data. With an offset it is converted to UTC. A `datetime` refuses an offset.
- MySQL names the failing row within an `INSERT` ("at row 3"), which gives the line in the file. For a broken key or check it names none, and with triggers the row can be one of a trigger's own statement, so then there is no line.
- At most 1,017 columns, InnoDB's limit, and fewer `longtext` ones.
- The [2.10l plan](../plans/2.10l-import-csv.md) has what was measured.

### Public demo (2.10m)

Decided 2026-12-22: the demo gets one of the two servers, MariaDB, because it needs less memory (about 120 MB after the start, MySQL 350 to 420 MB). The server has 4 GB, shared by the app, PostgreSQL and SQL Server.

- **One switch:** `COMPOSE_PROFILES` in `.env` (`mssql`, `mariadb` or both). It starts the sample, and the app offers a sample to guests only when its profile is in that list.
- **Locked down at the end of the load:** a read-only server, one user that may only read, and every other account locked. No new secret.
- **`max_allowed_packet` is 64 KB,** because neither the driver nor the server limits a row, and `QueryExecution:MaxRowBytes` cuts it too late.
- **Accepted:** guests share a user, so one can see and end another's query. MariaDB has no setting against it.
- MariaDB's errors 41, 42, 201 and 202 (temporary disk space) count as a limit reached.
- What guests can and can't do: [security.md](../security.md#public-demo). Running it: [hosting.md](../hosting.md#14-mariadb). The [2.10m plan](../plans/2.10m-demo.md) has what was measured.

## Contract changes

All are additive, except the two of 2.10m.

| Where | Change | Step |
|---|---|---|
| `ServerType`, the API's server type names | New `MySQL` | 2.10a |
| `ConnectionEncryption.ProblemFor` | Allows `prefer`, `require` and `verify-full` for MySQL too. Today it treats every type but PostgreSQL as SQL Server. | 2.10a |
| `sqlDialect.ts` | New `hasSchemas`, optional: only MySQL has it (`false`) | 2.10a |
| `IDatabaseClient` | New `ProductName`, for the assistant (all three providers) | 2.10f |
| Plan column's `dataTypeName` | New `mysql-json`, `mariadb-json` | 2.10h |
| `sqlDialect.ts` | New `analyzeReadOnly`, optional: only MySQL has it (`true`) | 2.10h |
| `IActivityReader.CancelQuery`, `POST serverActivity/cancel` | Takes the session's `sessionKey`, as `TerminateSession` does; PostgreSQL ignores it (but one over 50 characters is now a `400` there too), SQL Server still refuses | 2.10i |
| `IActivityReader.GetLocks`, `GET serverActivity/locks` | Returns `ServerLocks`; the answer gains `onlyWaitedFor` (true on MariaDB only) | 2.10i |
| `sqlDialect.ts` | MySQL gets `slowRollback`, and a new optional `lockedTablesInLocks` (`false`, only MySQL has it) | 2.10i |
| `TableCopyLimits.NameMaxLengthOf`, `sqlDialect.ts` | 64 for MySQL | 2.10k |
| `GET auth/settings` | `demo.sqlServerConnectionName` is replaced by the list `demo.otherSamples` (`serverType`, `name`) | 2.10m |
| `POST demo/connect`, `POST demo/reconnect/{connectionId}` | `?sqlServer=true` is replaced by `?serverType=` | 2.10m |

Nothing changes in the app's own database. The server type and the encryption mode are stored as they are today; the 2.10a plan confirms that no migration is needed.

## Testing

- **Unit tests:** a new project `tests/MDBNavigator.Providers.MySql.Tests`, without Docker: the splitter, cell values, the error describer, quoting and literals, and the copy and import SQL.
- **API tests on both servers.** Each `MySql<Feature>Tests` class is written once, as an abstract class, and runs twice: with a MySQL and with a MariaDB container, one of each for the whole run. A test that applies to one server only says why.
- **Architecture tests:** the new projects, and MySqlConnector among the packages forbidden in pure projects.
- **TLS check** (`tools/tls-check`): MySQL and MariaDB with a certificate, with the right and the wrong name.
- **UI unit tests** for the dialect, backtick quoting and the two plan parsers.
- **CI** runs all of it. Its image job also builds and starts both samples and checks their data. Testcontainers.MySql and Testcontainers.MariaDb are MIT, and take the version of the other Testcontainers packages.

## Steps

Each step ends with a working app, green tests and its docs updated. One commit per step on `2.10-mysql`.

| Step | Contents | Needs |
|---|---|---|
| **2.10a** Connect and tree | Provider project, server detection, encryption, tree; connect dialog; hidden schemas; test projects, both containers, CI | – |
| **2.10b** Run scripts | Splitter with `DELIMITER`, streaming, cell values, limits, Stop | a |
| **2.10c** Errors, messages, editor | Error describer, warnings, `mysql` editor language | b |
| **2.10d** Sample databases | Sakila on both servers, the two Compose profiles | a |
| **2.10e** Scripts | Script generator and templates | b |
| **2.10f** Autocomplete, assistant | Completion schema, backtick quoting, prompts | c |
| **2.10g** ER diagram | Tables and foreign keys | a |
| **2.10h** Plan viewer | Explain and Analyze, two parsers | c |
| **2.10i** Server activity | Sessions, locks, sizes, Cancel, End session | b |
| **2.10j** Edit data | Rows, filter, review script, apply | b |
| **2.10k** Copy a table | Temporary name and rename, many-row inserts | e, f |
| **2.10l** Import CSV | The same way of writing, type labels, failing line | k |
| **2.10m** Public demo | MariaDB as a sample database in the demo | all |

## How the steps are built

As in 2.8 ([how](sql-server.md#how-the-steps-are-built)): an Opus agent writes the plan, a second agent reviews it, a Sonnet agent writes the code, an agent runs the checks, a fresh agent reviews the code, and the step is committed on `2.10-mysql`.

A step stops and waits for the owner when a question touches this spec, a check still fails after two rounds of fixes, a PostgreSQL or SQL Server test would have to change, or the step is 2.10m.

**Before 2.10a:** Docker must run on the owner's machine, because every step tests against real servers.

## Risks

| Risk | What we do |
|---|---|
| The two servers drift further apart. | Every API test runs on both; differences go through `MySqlServerInfo`. |
| A statement goes on in the server after Stop. | After 1.5 seconds the app ends the run's session; when the server refuses that as well, the app gives up after 10 seconds and says so (2.10b). The servers refuse both commands while the session is inside another user's function, so this is a limit of theirs: seen by hand with `select slowf(id) from big`, 1,000 rows, `slowf` root's with `DO SLEEP(0.1)`, run as another user, Stop after 1.5 s: MariaDB gave up after 10 s in 4 of 4 runs; MySQL in 2 of 4, the other two were cancelled after 5.5 s and 8.4 s. `select sum(slowf(id)), sum(sleep(0.1)) from big` ended after 0.6 s. So a query that calls another user's function usually ends within a few seconds; one that spends nearly all its time inside such a function, like another user's procedure, may have to be given up. |
| Behind one address with several servers (a load balancer), the driver's `KILL QUERY` can reach another server and end a query of the same user whose session has the same number there. Seen with two MariaDB servers behind a proxy. | Open: the driver checks nothing. The app's own `KILL` is checked and isn't sent there. The cure would be to send `KILL QUERY` ourselves as well, after the same check. |
| A `KILL` from the activity view reaches another session with the same number: after a restart, or on another server behind the same address. | The session key, checked on the same connection right before the `KILL` (2.10i). |
| Copy and import are slower than with bulk copy. | Accepted for safety (decision 12): 10 to 14 seconds for a million rows. |
| A lost connection leaves a temporary table behind. | Its name says where it comes from, and the message names it (decision 13). |
| A script that changes `sql_mode` is split by the old rules. | Documented. |
| More containers make the tests slower and need more memory. | One container per server for the whole run. |

## Later

- Recognising a procedure's body without `DELIMITER`.
- Events and triggers in the tree.
- MariaDB's sequences, and its Oracle mode.
- MariaDB accounts with `ed25519` or `parsec`. They stay unsupported for now (the owner, 2026-12-20); the MIT package `MySqlConnector.Authentication.Ed25519` would add them.
- A way to let an administrator set the statement that stops a query, for Amazon RDS (`mysql.rds_kill_query`).

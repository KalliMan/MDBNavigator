# MS SQL Server support

What MDBNavigator does with a Microsoft SQL Server connection, and how the work is cut into steps. This covers roadmap step **2.8** (2.8a–2.8n). Each step gets its own plan in `docs/plans/2.8x-*.md`, written just before it is built; this spec is what every plan must agree with. A plan that needs to change something here says so in its Decisions section, and the spec is changed in the same step.

Status: written 2026-12-14, for the owner's review before any step starts.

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

- **Everything MDBNavigator does for PostgreSQL also works for SQL Server:**
  - connect, browse the tree, generate scripts;
  - run scripts with streamed results, limits and Stop;
  - the error place, messages, autocomplete;
  - the ER diagram, the plan viewer, server activity;
  - edit data, copy a table, import CSV;
  - the AI assistant.
- **It feels native to someone who uses SQL Server Management Studio (SSMS):**
  - scripts split at `GO`;
  - names quoted with `[ ]`;
  - T-SQL templates;
  - values written the way SQL Server writes them.
- **The two providers sit side by side behind `IDatabaseProvider`, and neither knows about the other.** Each feature works the same way in the UI and the API, whichever server a connection points to. Where SQL Server can't do something, the UI doesn't offer it; it never shows an action that fails.
- **PostgreSQL behaviour does not change.** The PostgreSQL API smoke tests pass unchanged after every step. The exceptions are the one contract change listed below, which is additive, and one UI change made in 2.8b: a tree node without menu items no longer opens an empty menu. For PostgreSQL those are the Databases and Programmability folders, the Columns, Indexes and Constraints folders, each column, index and constraint, and the loading and error rows.
- The work is reviewable: one spec, one plan per step, one commit per step, each step tested.

## Non-goals

- **Windows authentication, Microsoft Entra ID and certificate sign-in.** Only SQL Server logins (user name and password) are supported. The app runs on a server, often in Docker, where Windows sign-in has no meaning.
- **Named instances (`host\instance`) and the SQL Server Browser service.** A connection is a host and a port (default 1433). The connection guard already accepts only a plain host name or IP address.
- **sqlcmd mode:** `:r`, `:setvar`, `$(variables)`. The same goes for psql's backslash commands on the PostgreSQL side.
- **Copying a table between PostgreSQL and SQL Server.** That is its own roadmap item, "Copy a table across database types". 2.8 copies SQL Server to SQL Server.
- **Checking the server's TLS certificate** was not part of 2.8: see decision 4. Done in 2.9 ([plan](../plans/2.9-tls-certificates.md)).
- **SQL Server Agent jobs, SSIS, replication and Always On views:** anything SSMS shows beyond databases and their objects.

## Decisions

Decisions 1–8 and 8a are the owner's (2026-12-14; 8a was added after the 2.8b plan review, and numbered so that the later numbers, cited across the plans and the code, stay as they are). Decisions 9 onwards are the planner's; the owner reviews them with this spec, and any point the owner objects to is changed before the step that needs it.

### The owner's

1. **Full parity with PostgreSQL**, delivered as many small steps, each with its own plan, built one after another.
2. **Built by agents, committed on a branch.** Each step goes through planning, plan review, building, code review and checks, done by agents (see [How the steps are built](#how-the-steps-are-built)). Agents commit each finished step on the branch `2.8-sql-server`; nothing is pushed. The owner reviews the branch and merges it. This is an exception to "the owner commits", for this branch only, and is recorded in CLAUDE.md.
3. **Scripts split at `GO` lines**, as in SSMS and sqlcmd. A batch is what the app calls a "statement" everywhere else: one `StatementStarted`, one `StatementFinished`, one line in the Messages tab.
4. **TLS works as it does for PostgreSQL today: encrypted, certificate not checked** (`Encrypt=True; TrustServerCertificate=True`). Npgsql's default (`SslMode=Prefer`) doesn't check the certificate either, so both server types behave alike. Local and Docker SQL Servers, which have self-signed certificates, connect without extra steps. Checking certificates for both types is a later roadmap item. (2.9 added the choice; the default is still this.)
5. **The sample database is Sakila** (the SQL Server port of the database Pagila was made from), plus a `demo.measurements` table of a million rows, as on the PostgreSQL side. The same data on both sides makes the later cross-type copy easy to show.
6. **SQL Server's Docker image is allowed for tests, CI and Compose.** It is free (Developer and Express editions) but not open source, so it is a second exception to the licence rule, like axe-core: never part of the app's image. The NuGet packages stay permissive: `Microsoft.Data.SqlClient` (MIT), `Testcontainers.MsSql` (MIT).
7. **The public demo runs SQL Server Express in a container on the current server** (decided 2026-12-15, at step 2.8n; CX23, 4 GB), limited to 2 GB, and one setting in `.env` switches it off. How: "The public demo (2.8n)" below. The options were:
   - SQL Server Express (free, production use allowed), on the current server or on a bigger one (CX33 with 8 GB, about €3 a month more than today's CX23);
   - the Azure SQL Database free offer;
   - no SQL Server in the demo.
   Nothing before 2.8n changed the demo.
8. **The spec and the plans should show good practice to someone reading the repository.** Decisions come with their reasons, steps are small, and each step's verification is a list of commands and what their output proves.
8a. **The connection guard's `Public` mode refuses MS SQL Server; `AllowList` and `Off` allow it** (2026-12-14, from the 2.8b plan review). SQL Server can answer a login with "go on to this other server" (TDS routing, as Azure SQL Database's `Redirect` connection policy and Always On read-only routing use it), and SqlClient follows it to a host it resolves itself, past the guard's address check. With open sign-up, a SQL Server anyone can set up could otherwise send the app's connection into the server's own network. An allow-listed server is one the administrator trusts, redirects included; `Off` checks nothing. The guard refuses before anything is sent, on connect, reconnect, a saved connection and every request, with `400` and the guard's usual error. The UI still offers MS SQL Server and shows the message. The demo runs in `AllowList`, so this doesn't stand in the way of 2.8n.

### The planner's

9. **Supported servers:** SQL Server 2019 and later, on Windows or Linux. Tests run against SQL Server 2022 in Docker.
   - Azure SQL Database and Azure SQL Managed Instance should work (they speak the same T-SQL), but are not tested, and the docs say so. One thing to know: the provider connects by IP address (the guard's), and Azure SQL Database's gateway needs the server name, so it refuses a login made by IP address (error 40532) unless the user name is written as `user@servername`.
   - SQL Server 2025's new `json` and `vector` types are shown (see [cell values](#results-and-cell-values)) but get no special handling beyond that.
10. **Driver: `Microsoft.Data.SqlClient`, with Dapper for catalog reads**, as the PostgreSQL provider uses Npgsql with Dapper.
    - The plan for 2.8b lists the driver's dependencies with their licences.
    - The app's image is `aspnet:10.0` (Debian, with ICU). It must stay a culture-aware image: SqlClient doesn't work in .NET's invariant-globalization mode.
    - Version 8.0 brings no Azure packages (Entra ID sign-in is a separate package, not used). Its native network library for Windows (`Microsoft.Data.SqlClient.SNI.runtime`) is under Microsoft's own licence, so the provider excludes it from every build, and SqlClient uses its managed network code on every system. The full list of dependencies is in the 2.8b plan.
11. **The connection string:**
    - the IP addresses that `IConnectionGuard` returns, tried in order, for every request (each request opens its own connection), as the PostgreSQL client does: after SqlClient fails, the next address only after a network failure, never after the server answered. Unlike Npgsql, SqlClient spends its whole connect timeout (15 seconds) on an address that refuses, so each address but the last is first checked with a plain TCP connect of at most 2 seconds and skipped if nothing answers; the last address is always opened by SqlClient, so its own error reaches the user;
    - `Application Name=MDBNavigator`;
    - TLS as in decision 4;
    - SqlClient's connection pooling, as Npgsql's: without SqlClient's blocking period after a failed connect (`PoolBlockingPeriod=NeverBlock`), so a connect right after starting the server isn't answered with the old error, and without its login retry (`ConnectRetryCount=0`), which would hold back an error such as a database the login can't open for 10 seconds;
    - no MARS.
    The "default database" field works as for PostgreSQL: empty means the login's default database (usually `master`).
12. **A provider declares its features; the UI shows what the connection's provider declares.**
    - The connect and reconnect results gain `features`: a list of names, in this order: `RunQueries`, `Scripts`, `Autocomplete`, `Assistant`, `Diagram`, `Plan`, `ServerActivity`, `CancelQuery`, `EditData`, `CopyTable`, `ImportCsv`. Connecting and browsing the tree (databases, tables, views, procedures, functions, a table's definition) is no feature: every provider does it.
    - PostgreSQL declares all of them.
    - SQL Server declares a feature in the step that builds it, so the UI never offers a half-built feature in between: `RunQueries` in 2.8c, `Scripts` in 2.8f, `Autocomplete` and `Assistant` in 2.8g, `Diagram` in 2.8h, `Plan` in 2.8i, `ServerActivity` in 2.8j, `EditData` in 2.8k, `CopyTable` in 2.8l, `ImportCsv` in 2.8m.
    - The Copy Table and Import CSV dialogs and the assistant read the completion schema, so a provider declares `Autocomplete` before or with `CopyTable`, `ImportCsv` and `Assistant`.
    - The UI hides the menu items, Explain and Analyze, Ask AI, Suggest a fix and Sessions' Cancel that the connection's server type lacks, and disables Run with "Not available for MS SQL Server.". A tab whose server is disconnected has no connect result, so it hides nothing and keeps its buttons disabled, as before.
    - When it is done, SQL Server lacks only `CancelQuery` (see [server activity](#server-activity)).
    - Why the server declares them rather than the UI keeping its own table: one source of truth, and the API refuses a call to a missing feature with `400` "Not available for MS SQL Server." Every member of a client part behind a missing feature throws `FeatureNotAvailableException` (a `NotSupportedException`), which the API maps to that answer (a run or a table copy, which work in the background, report it as a failed run over the hub, with that message).
13. **The UI knows the dialect from the connection's `serverType`.** It looks it up by `connectionId` (`findConnection(...).connectedResult.serverType`), because the tree, the workspace views and the editor target carry only the connection id. A query tab switched to another server (1.2d) follows its new server's dialect.
    - One small module, `sqlDialect.ts`, holds per server type the following. Each value joins it with the first caller that needs it; a server type gets its own values in the step that uses them, and until then PostgreSQL's (what the app did before it knew a second type).
      - default port (5432, 1433), default schema (`public`, `dbo`) and the editor language: in 2.8a, with PostgreSQL's values; SQL Server's port in 2.8b, editor language in 2.8d, schema in 2.8f;
      - whether the edit dialog keeps a value's kind of line breaks: 2.8k, first for SQL Server only, and for both servers since the fixes after it;
      - name length limit (63, 128): 2.8l, and for the import 2.8m. (The system schemas a copy target leaves out, also planned here, need no value: SQL Server's completion schema has none.)
      - the import type labels: 2.8m.
    - Everything else asks it, and nothing compares `serverType` by hand.
    - Identifier quoting and the reserved words are not in it: only completion quotes names in the UI, and completion is registered per editor language, so each language's completion has its own (2.8g).
14. **Error describers: one per provider, chosen by the exception.**
    - Each provider registers its own describer.
    - The single `IDatabaseErrorDescriber` the app resolves asks each provider's describer in turn, and the first that recognises the exception's type answers.
    - The interface gains `IsCancellation(Exception)`: whether the exception reports a cancelled command (an `OperationCanceledException`, or the driver's own error for it, such as PostgreSQL's 57014). The API's error middleware uses it for a request the client has given up on.
    - `QueryExecution` and `TableCopyExecution` decide `Cancelled` by their own cancellation token, whatever the driver threw, and name no driver's error: 57014 is also what a `statement_timeout` gives, so the exception alone can't tell the user's Stop from a time limit.
15. **Result sets are numbered per run.** A T-SQL batch can return several result sets, so "a result set's index is its statement's index" can't hold. See [Contract changes](#contract-changes). This is done in 2.8a for both server types, before any SQL Server code exists.
16. **An error stops the script after its batch, unlike SSMS.** SSMS goes on to the next batch after a failed one, but MDBNavigator stops the whole script at the first failing statement, as `sqlcmd -b` does. The same rule holds for PostgreSQL, and it is the safer default for scripts that change data.
    - Within a batch, SQL Server itself decides what an error does. Some errors end only their statement, and the batch goes on in the server.
    - The docs say so and point to `SET XACT_ABORT ON` and `TRY…CATCH`.
17. **One test container per server type.** All SQL Server API tests share one xUnit collection with one SQL Server container, because each one takes about 2 GB and 20–40 seconds to start. The PostgreSQL collections stay as they are.

## Behaviour by feature

Each section says what a SQL Server connection does and names its step. Where nothing is said, SQL Server behaves as PostgreSQL does in `docs/api.md`.

### Connect (2.8b)

- **The connect dialog offers "MS SQL Server"** (0.6b hid it). Choosing it sets the port to 1433 when the port field is empty or still holds 5432.
- **Saved connections:**
  - They work as they do now.
  - "Same server" for a remembered password compares the port with the server type's default port.
  - SQL Server logins are case-insensitive under the usual server collation, but the comparison stays case-sensitive for both types. It is the safe side: at worst the password must be typed again.
- **The reconnect dialog fills in a SQL Server connection's settings** as it does for PostgreSQL (`App.tsx` checks for PostgreSQL only today).
- **Connect errors show SqlClient's message.** It names the login, never the password. A login failure is SQL Server error 18456, whose message deliberately says no more than "Login failed".

### Tree (2.8b)

- **Databases:** every online database the login can open (`HAS_DBACCESS`), newest first, as for PostgreSQL. A contained database's own user gets only that database: `HAS_DBACCESS` says yes for `master` and `tempdb` too, but such a user can't connect to them.
  - `model` is left out. It is the template for new databases, and PostgreSQL's templates are left out too.
  - `master`, `msdb` and `tempdb` are listed.
- **Tables, views, procedures and functions:**
  - Built-in schemas are left out: `sys`, `INFORMATION_SCHEMA`, `guest` and the `db_*` role schemas.
  - Objects are sorted by schema and name.
  - Functions are scalar, inline table-valued and multi-statement functions, CLR ones included.
  - Procedures include CLR procedures.
    - Objects SQL Server ships itself (`is_ms_shipped`, such as `msdb`'s own tables and procedures) and temporary tables (`#name`, `##name`, which `tempdb` lists) are left out too.
- **Table definition:**
  - **Columns:** the type as SQL Server names it. The length is in characters (not bytes for `nvarchar`), and `max` is shown as `max`. Precision and scale come with `decimal`.
  - **Indexes:** the same categories as PostgreSQL (primary key, unique constraint, unique index, regular).
  - **Constraints:** `PRIMARY KEY`, `FOREIGN KEY`, `UNIQUE`, `CHECK` and `DEFAULT`.
  - A missing table gives empty lists, as for PostgreSQL.

### Running scripts (2.8c, 2.8d)

**Splitting:**
- A line that holds only `GO` splits the script. Case doesn't matter, and blanks and a trailing `--` comment are allowed on the line.
- A `GO` inside a `/* */` comment (they nest in T-SQL), a `'…'` string or an `N'…'` string, a `[…]` name or a `"…"` name does not split. A `--` comment ends at a line break or a lone carriage return, as it does for SQL Server (checked).
- **`GO` with a count (`GO 5`) is refused before anything runs**, with a message that names its line. Repeating a batch would make one "statement" run several times, which the Messages tab can't show honestly.
- Empty batches are dropped. A batch's line is that of its first character that isn't blank or a comment; its offset is where its text starts, comments before it included, as for PostgreSQL.

**Running:**
- Each batch is sent as one command, as it is.
- Each batch commits on its own unless the script opens a transaction.
- A transaction still open when the script ends is rolled back by the run itself (`IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION`, after `NOEXEC`, `FMTONLY` and `PARSEONLY` are switched off, which would hide it) before it reports its end. The isolation level is set back to `READ COMMITTED`, because the pool never resets it. A value is read back (`SUSER_SNAME() = ORIGINAL_LOGIN()`, which holds for a login and for a contained database's user alike, unlike a comparison of SIDs): when it doesn't come, because `SHOWPLAN_XML` or `SHOWPLAN_TEXT` is on (can't be switched off in that batch) or `EXECUTE AS` or `SETUSER` is on (the pool can't reset such a session), the connection is closed instead of pooled and the server rolls back. The pool alone would keep the closed connection's transaction, and its locks, until the connection is used again.

**Result sets:**
- A batch may return any number of result sets, and each one gets its own tab.
- `StatementFinished.resultSetCount` counts them, and `rowCount` adds up their rows.
- `recordsAffected` is SqlClient's total for the batch, and `-1` when nothing reported a count (for example with `SET NOCOUNT ON`).

**Limits:**
- The row limit per result set, the bytes per row (cut values), the time per run and the rows per run all work as for PostgreSQL.
- The command timeout works as for PostgreSQL: null keeps the driver's default, 0 means none.
- At the row limit, SQL Server cancels the batch only when cancelling can't undo or skip anything: a cancel ends the whole batch on the server, so nothing after the `SELECT` would run. That means:
  - no transaction is open;
  - the batch starts with `SELECT` or `WITH`, and has one `SELECT` outside parentheses (others joined to it by `UNION`, `EXCEPT` or `INTERSECT` are part of it);
  - the batch contains none of `INSERT`, `UPDATE`, `DELETE`, `MERGE`, `INTO`, `EXEC`, `EXECUTE`, `BEGIN` or `COMMIT`, nor any other word of a statement that changes, reports or returns something (`SET`, `DROP`, `PRINT`, `FETCH` from a cursor, …; the 2.8c plan lists all 46 and the `FETCH` rule).
- Any other batch is read to its end and the rest of its rows are discarded, as for PostgreSQL. The plan for 2.8c lists the exact word rules and their tests.

**Stop:**
- Stop sends SqlClient's cancel, which aborts the batch on the server.
- For that, a batch is run and read with SqlClient's synchronous calls, on a thread of its own. With the asynchronous ones the cancel never goes out while SQL Server keeps sending anything, so an endless loop ran on after Stop and past the time limit (found 2026-12-15, SqlClient 8.0.0).
- A cancelled run ends as `Cancelled`, because the run's own cancellation token is cancelled, whatever SqlClient throws (decision 14).

### Results and cell values (2.8c)

The categories come from the shared `DbTypeCategories` mapper, corrected where SQL Server knows better (`json` is `Json`). Values are JSON chosen so that nothing is lost, as for PostgreSQL.

| SQL Server type | JSON | Category |
|---|---|---|
| `tinyint`, `smallint`, `int` | number | Number |
| `bigint`, `decimal`/`numeric`, `money`, `smallmoney` | string | Number |
| `real`, `float` | number (SQL Server has no NaN or infinity) | Number |
| `bit` | boolean | Boolean |
| `date` | `2026-01-22` | DateTime |
| `time` | `15:19:01.7853`; trailing zero digits of the fraction dropped, as for PostgreSQL | DateTime |
| `datetime`, `datetime2`, `smalldatetime` | `2026-01-22 15:19:01.785`, the same layout as PostgreSQL's `timestamp`, so sorting by text works | DateTime |
| `datetimeoffset` | `2026-01-22 15:19:01.785 +01:00`, in the offset the value was stored with. SQL Server keeps the offset, and converting to UTC would lose it. Values with different offsets don't sort in time order. | DateTime |
| `uniqueidentifier` | string, upper case, as SQL Server writes it | Other |
| `char`, `varchar`, `nchar`, `nvarchar`, `text`, `ntext`, `sysname`, `xml` | string | Text |
| `json` (2025) | string | Json |
| `vector` (2025) | string (its JSON array text) | Other |
| `binary`, `varbinary`, `image`, `rowversion` | `0x0A1B…`, SQL Server's hex form, upper case | Binary |
| `sql_variant` | its value, by the rules above; a `date` in it reads as `2026-01-22 00:00:00`, because SqlClient gives it as a `DateTime` | Other |
| `hierarchyid`, `geometry`, `geography` | their bytes as `0x…`. The driver can read them as values only with a Microsoft package that is not open source. `SELECT col.ToString()` gives their text. | Binary |

- These rules live in the SQL Server provider's own `SqlServerCellValue`, with unit tests, next to PostgreSQL's `JsonCellValue`.
- The UI's `cellValue.ts` names both files, and CLAUDE.md's sync list gets the pair.
- Cut values use the shared rules (`CutCellText`, moved to `Providers.Abstractions` so both providers use one copy).

### Errors and messages (2.8d)

- **The error message** is SQL Server's, in the SSMS style: `Msg 207, Level 16, State 1: Invalid column name 'x'.`
  - When the server sends several errors (for example "Cannot insert…" followed by "The statement has been terminated."), all of them come, one per line.
  - For an error inside a procedure or a trigger, and for a compile error in the procedure, function, trigger or view the batch creates or alters, the line `Procedure: dbo.name, line 12` follows. The name is as SQL Server reports it: as the call names it (`p`, `dbo.p`, `db.dbo.p`), bare for a trigger and for the module being created (checked in 2.8d). It takes the place of PostgreSQL's `QUERY` and `CONTEXT` lines. An error inside a function the batch calls has no such line: SQL Server reports it at the calling statement.
  - `The statement has been terminated.` (3621, which SQL Server sends after an error that ended its statement) follows the error it belongs to, as in SSMS, and is not a message.
- **The error place:**
  - SQL Server reports a line within the batch, not a character position. The describer turns it into an offset in the script: the first character on that line that isn't blank.
  - The editor marks the word there, and the Error tab names the line.
  - An error inside a procedure or trigger the batch calls has no place in the user's text (`errorOffset` is null), as for PostgreSQL. An error in the procedure, function, trigger or view the batch itself creates or alters has one: its text is the batch, and SQL Server counts its lines there. SQL Server reports an error inside a function at the statement that called it (checked in 2.8d), so it is placed there.
  - An error inside dynamic SQL (`EXEC ('…')`, `sp_executesql`) comes with a line of that string, and nothing says so. When that line of the batch starts inside a string literal, the error has no place, since a wrong mark is worse than none. When it doesn't, it is marked on the batch's line with that number, which may be the wrong line.
- **Classification for the demo's violation count** (`DatabaseErrorKind`):
  - **PermissionDenied:** an error that only means "not allowed", or a read-only database: 229, 230, 262, 297, 300, 916, 2571, 3505, 3906, 4834, 5812, 6102, 8189, 15247, 27219.
  - **LimitReached:** a timeout, lock timeout or resource limit: -2, 701, 1101, 1105, 1204, 1222, 1827, 8645, 8649, 8651, 9002.
  - **Other:** everything else, including the errors SQL Server words as "does not exist or you do not have permission" (1088, 3701, 5011, 15151, 15406, 15517): SQL Server hides on purpose which of the two it is, and a mistake must not count.
  - The first listed error of a batch decides. Each number has a unit test (2.8d). Azure SQL Database's own numbers are not listed: the demo doesn't use it.
- **Messages:**
  - `PRINT` and `RAISERROR` with severity 10 or less arrive as `Notice` with severity `INFO`. SQL Server has no word like PostgreSQL's NOTICE or WARNING, only a number.
  - Informational warnings, such as "Null value is eliminated by an aggregate", come the same way.
  - The server buffers `PRINT` output, so it can arrive late; `RAISERROR (…, 0, 1) WITH NOWAIT` arrives at once. The docs say so, as SSMS users know.
- **The editor** uses Monaco's built-in `sql` language, whose keywords are T-SQL, for a tab whose server is SQL Server. The language switches when the tab moves to another server. `monaco-sql-languages` has no T-SQL mode.

### Scripts from the tree (2.8f)

- Names are quoted with `[ ]`, and a `]` in a name is doubled.
- The UI's default schema is the dialect's (`dbo`), not `public`.

| Script | SQL Server form |
|---|---|
| Select Top 100 / All | `SELECT TOP (100) * FROM [s].[t]` / `SELECT * FROM [s].[t]` |
| New table | `CREATE TABLE [s].[MyTable] ([Id] int IDENTITY(1,1) NOT NULL, CONSTRAINT [PK_MyTable] PRIMARY KEY ([Id]));` |
| Create script of a table | Read from the catalog:<br>• columns with type, `NULL`/`NOT NULL`, `IDENTITY(seed,increment)`, computed columns with `PERSISTED`, and the column collation when it differs from the database's;<br>• defaults, primary key, unique, check and foreign key constraints; one that SQL Server named itself gets no name;<br>• the other indexes, except special ones (XML, spatial and the like).<br>The other indexes, the foreign keys, and then the statements that switch off disabled constraints and indexes are batches of their own, after the table.<br>A comment at the top names the main things this table has and the script leaves out: triggers, permissions, statistics, special indexes, partitioning, compression, filegroups, system versioning and so on. It is absent when nothing is left out. A second one names what the login may not see (no `VIEW DEFINITION` permission) and what can't be made without it, and says that it may not see everything the table has (security policies and permissions are hidden from it). A column of a type it may not see gets its base type, here and in the tree. When every column is left out, only the comments remain. |
| Insert script | `INSERT INTO [s].[t] (cols) VALUES (DEFAULT, …);` without identity, computed, `rowversion` and period columns, which SQL Server doesn't take in an insert. With no other column: `INSERT INTO [s].[t] DEFAULT VALUES;` |
| Drop | `DROP TABLE` / `DROP VIEW` / `DROP PROCEDURE` / `DROP FUNCTION` `[s].[n];` |
| Procedure, function and view definitions | The text as stored (`sys.sql_modules`), with `CREATE OR ALTER` for `CREATE` and the object's current schema and name, followed by `GO`: as stored it would fail next to the original, or bring back an old name. A `GO` alone on a line of the text is written `[GO]`, so the definition is one batch. An indexed view's indexes follow, because altering the view drops them, and a comment names what is not made again and that a script stopped in between leaves the view without its indexes. A module with `EXECUTE AS SELF` gets a comment too (SQL Server makes SELF whoever runs the `ALTER`), and one that is signed (running it drops the signature). `SET` lines only for a module made with `QUOTED_IDENTIFIER` or `ANSI_NULLS` off.<br>An encrypted module gives `-- The definition of [s].[n] is encrypted.`; a CLR module, and one the login may not see, a comment that says so. |
| New procedure, function and view templates | `CREATE OR ALTER PROCEDURE` / `FUNCTION` / `VIEW` with a short T-SQL body: `SET NOCOUNT ON`, a parameter with `OUTPUT`; followed by `GO` |

### Autocomplete (2.8g)

- **The completion schema** works as for PostgreSQL:
  - `searchPath` is the login's default schema, then `dbo`;
  - built-in schemas are left out;
  - the same caps apply; the search path's schemas come first, so a cap cuts the others;
  - types have their length, as in the create script; a type the user made has its name alone, as in the tree;
  - `functions` has the synonyms too, and `caseSensitive` says whether names that differ only in case are two names.
- **There is no T-SQL parser in the editor library**, so for SQL Server tabs the cursor context comes from a small reader of the words around the cursor. Statements end at `;`, at a `GO` line, and where a word starts the next one:
  - after `FROM`, `JOIN`, `APPLY`, `USING`: tables, views and functions; after `UPDATE`, `INTO`, `MERGE` and the like: tables and views. In all these places, and after `EXEC`, synonyms too. With them the names the script makes itself: CTEs, temporary tables, table variables, and the aliases after `UPDATE` and `DELETE`;
  - after `EXEC`, also after `EXEC @result =`: procedures;
  - after `name.`: where an object is named (after `FROM`, `JOIN`, `EXEC`, `DROP TABLE` and the like) a schema's objects; elsewhere the columns of an alias or table, or a schema's objects; after `inserted.` and `deleted.`, the changed table's columns;
  - in an `INSERT`'s column list: the target's columns only; in its `SELECT`, only the query's own tables;
  - after a finished name or value: only the words that continue or follow the statement, from two typed letters on, because an alias may be typed there. An alias that begins such a word still gets it on Enter (`ord` gives `order`);
  - elsewhere: the statement's tables' columns, then functions, variables and keywords;
  - nothing in comments, strings and numbers, and where a new name is typed (`CREATE TABLE`, `ALTER TABLE … ADD`, `AS`, `DECLARE`).
  - It also understands three-part names (`db.schema.table`) far enough to complete the last part, when `db` is the connected database. Another database's names aren't known. After `USE other` the connected database's names are still offered.
  - It doesn't know: the columns of CTEs, derived tables, temporary tables and table variables; which tables belong to which subquery (all of the statement's count, as for PostgreSQL); procedure parameters; what follows `ON` in `GRANT`, `DROP INDEX`, `CREATE INDEX` and `CREATE TRIGGER`; an XML column after `CROSS APPLY t.`; what a synonym stands for, so it has no columns; built-in functions.
- Monaco's own suggestions (the words of the open tabs) are off for T-SQL. Enter after a word typed exactly as the list has it makes a line break, so `BEGIN`, `END` and `GO` can be typed on.
- **Quoting:**
  - A name is inserted bare when it is a regular T-SQL identifier and not a reserved word. Case doesn't matter in T-SQL, so `Customers` stays bare.
  - Otherwise it gets `[ ]`.
  - Whether `Film` and `film` are the same name is for the database to say (its collation). What is typed finds names in any case in both.
  - A function is inserted with its schema: T-SQL calls a scalar function only that way.
- **Order:** columns, tables, views and synonyms, schemas, functions and variables, then keywords; but a name or keyword typed in full comes first, so Enter never takes a longer one. For that the list is made again at every letter.
- **One name in several schemas:** of the objects with the same name, the one that the plain name means is listed first, so Enter takes it; the others are inserted with their schema, `dbo` too when the login's default schema hides its object. An object typed in full is listed even if its kind doesn't fit (a procedure after `DROP TABLE`), so Enter doesn't take another schema's table instead.
- `sp_rename` also drops the cached schema.

### ER diagram (2.8h)

- Tables and foreign keys from the catalog, with the same caps (200 tables, 20,000 column rows) and `truncated`. The endpoint's answer and the UI are PostgreSQL's, unchanged.
- The tables are those the tree lists, temporal history tables too; no views, as for PostgreSQL. The history tables come last, so the caps cut them first: SQL Server names an unnamed one `MSSQL_TemporalHistoryFor_<id>`, which by name would sort among the real tables and take boxes from them.
- SQL Server partitions are not separate tables, so nothing needs lifting.
- Graph node and edge tables are ordinary tables here. The columns SQL Server adds to them are left out, as in autocomplete; an edge constraint is no foreign key and is not drawn.
- Every foreign key is drawn the same way, a disabled one too.
- A login sees its own tables and the keys between them; a key to a table it may not see is missing.

### Plan viewer (2.8i)

- **Explain** runs the batch with `SET SHOWPLAN_XML ON`: nothing executes. The switch is proved with a harmless batch before the user's is sent.
- **Explain Analyze** runs it with `SET STATISTICS XML ON`, inside a transaction that is rolled back afterwards. A trigger can end a transaction, so it is guarded, and the run says so if changes stayed or may have (the 2.8i plan, P3 and P4; docs/security.md lists what can stay).
- The plan comes back as SQL Server's showplan XML, as one string in a column `QUERY PLAN` of type `xml`. The provider's own format is the contract `IQueryRunner.StreamPlan` already describes.
- **Accepted input:** one batch (no `GO`) whose first word is `SELECT`, `WITH`, `INSERT`, `UPDATE`, `DELETE`, `MERGE` or `DECLARE` (a statement with variables needs the line that declares them). Anything else is refused before it runs, as for PostgreSQL. Explain Analyze also refuses a batch with a word that could get around the rollback (`COMMIT`, `EXEC`, DDL, `OPENQUERY`, …). A batch with several statements gets one plan tree per statement, in order.
- **The UI reads showplan XML** into the same plan model the PostgreSQL JSON parser fills:
  - the operator (`PhysicalOp`, with `LogicalOp` when it differs) and its object;
  - estimated rows and subtree cost;
  - with Analyze: actual rows and executions over all threads, and the elapsed time of the slowest one (threads run side by side);
  - SQL Server's plan warnings and missing indexes.
  - Expensive steps and bad estimates are marked by the same rules.
- The parser is picked by the plan column's type (`json` or `xml`), so a plan stays readable after its server is disconnected. The viewer's PostgreSQL-specific wording ("PostgreSQL expected…") follows the server type.

### Server activity (2.8j)

- **Sessions:**
  - From `sys.dm_exec_sessions`, with `sys.dm_exec_requests`, `sys.dm_exec_connections` and `sys.dm_os_waiting_tasks`: user sessions only, without the request's own (`@@SPID`), active ones first, then those in a transaction, at most 500.
  - `state` uses the words the UI already knows:
    - `active` for a session with a running, runnable or suspended request;
    - `idle in transaction` for a sleeping session with an open transaction;
    - `rolling back`, a new one, for a session whose transaction is being undone, for example because it was ended;
    - `idle` otherwise.
  - `waitEvent` is the wait type, and `blockedBy` are the blocking sessions, from the waiting tasks (a parallel query's request doesn't name them).
  - `query` is the running statement's text, or the last batch of a session that runs nothing, cut as for PostgreSQL.
  - `sessionKey` is the session's start (`login_time`): SQL Server gives a closed session's number to the next one at once, so the number alone doesn't name a session. A session that is still logging in (its start is then 1900-01-01) is left out.
- **Locks:**
  - From `sys.dm_tran_locks`: resource type, mode, granted or waiting.
  - `relation` is `schema.table` for object, key, page and row locks in the connection's database.
  - Locks of one session of the same type, mode and table are one row with their number, because one statement can hold 100,000.
- **Table sizes:**
  - From `sys.dm_db_partition_stats`: rows, data bytes (heap or clustered index), index bytes and total bytes, largest first, at most 200.
  - Reading the size of a table waits for a session that is creating or changing it, or waits to (corrected in 2.8j: this said it takes no locks). Such tables are left out and counted in `lockedTables`, and there is a lock timeout of 3 seconds, as for PostgreSQL.
- **End session** is `KILL n`, sent only when session `n` still has the `sessionKey` from the list. A session that is already gone answers `done: false`, and so does another one under its number.
  - It ends the connection and rolls back the open transaction, which can take as long as the changes took. The UI says so before it asks.
- **Cancel query is not available.** T-SQL has no statement that cancels another session's query; `KILL` ends the whole session.
  - SQL Server doesn't declare `CancelQuery`, so the UI shows no Cancel button.
  - The API answers `400` "Not available for MS SQL Server."
- **Permissions:**
  - Without `VIEW SERVER PERFORMANCE STATE` (2019: `VIEW SERVER STATE`), SQL Server shows a login only the session that asks. The panel then says that other sessions need that permission.
  - Without `VIEW DATABASE PERFORMANCE STATE` (2019: `VIEW DATABASE STATE`), table sizes are a `400` with SQL Server's message.
  - `KILL` needs `ALTER ANY CONNECTION`.

### Edit data (2.8k)

- **Tables only:** a view is `404`.
- **Text forms:**
  - Values travel as text, in the form the query results show (corrected in 2.8k: this named `CONVERT`'s styles, which would show the same value in two forms in two tabs).
  - A typed text is saved as exactly the value it says, or refused with the reason. SQL Server's own conversions round, cut, read dates by the session's language and replace characters the column's code page lacks, all without an error. (PostgreSQL rounds a `numeric` by its column's scale; that stays.)
  - The concurrency check and the key compare exactly, not by the column's collation.
- **The filter:**
  - It runs inside a transaction that is always rolled back, with a 45-second timeout: less than the 60 seconds after which the browser gives up.
  - PostgreSQL's filter runs in a read-only transaction. SQL Server has none, so what a filter might change in this server by way of a function is undone instead. `OPENQUERY`, `OPENROWSET` and `OPENDATASOURCE` are refused, because what they do elsewhere isn't.
  - A filter that contains a `;` outside strings and comments, or whose parentheses, quotes or comments don't match, is refused: T-SQL needs no `;` between two statements. A `GO` line is a syntax error, because it is no separator here.
- **Tables that are read-only as a whole:** without an enabled primary key (a unique index doesn't count, as for PostgreSQL), and those whose key column is masked for the login, encrypted, or of type `sql_variant` or a CLR type; also while one of the rows shown has a key that reads like another one (a character that can't be shown, or that the column's code page has twice).
- **Read-only columns:**
  - `Identity` for identity columns: SQL Server never updates them, and inserts leave them out.
  - `Generated` for computed columns.
  - `Binary` for `binary`, `varbinary`, `image`, `rowversion`, `hierarchyid`, `geometry` and `geography`.
  - `Hidden` for encrypted columns and those masked for the login; `Unsupported` for `sql_variant`, `json`, `vector` and every type not known here.
- **Apply:**
  - One transaction, deletes, then updates, then inserts, as for PostgreSQL.
  - Values are `nvarchar` parameters; dates, `money` and `xml` are converted with an explicit style, so the session's language doesn't matter.
  - An update finds its row by the key and the changed cells' loaded values, null-safe; a delete by the key.
  - A statement that touches anything but exactly one row means the row changed since it was loaded. The count is the statement's own, not including what triggers touched.
  - An insert without values is `INSERT … DEFAULT VALUES`.
  - Each statement runs inside nested `BEGIN TRANSACTION`s, so a trigger's `COMMIT` saves nothing by itself; a marker row tells whether something was committed all the same. When something was, or when the server doesn't answer, the answer says that the changes may have been saved.
- **The review script** has the same statements with `N'…'` literals for the parameters, in `BEGIN TRANSACTION` … `COMMIT TRANSACTION` with `TRY`/`CATCH`, and stops, like the apply, at a statement that doesn't touch exactly one row. It is without the nested `BEGIN TRANSACTION`s, and says in a comment when the table has triggers.

### Copy a table (2.8l)

- **SQL Server to SQL Server**, between any two databases on connected SQL Servers.
- **The target list shows only servers of the source's type that declare `CopyTable`**, for PostgreSQL sources too (built in 2.8a). Copying across types stays its own roadmap item, and the API keeps answering with "Copying between different database types is not supported yet."
- **Reading the source:**
  - The rows are read with one `SELECT`, at `SNAPSHOT` when the source database allows that, so the copy is a consistent picture. (Corrected in 2.8l: a `SNAPSHOT` transaction around the catalog and the rows was planned, but SQL Server's catalog has no snapshots. Both definitions are read again after the rows instead.)
  - Otherwise rows that change during the copy may be missing, doubled or half old, and the result says so. Locking the whole source table to avoid that would block its users.
- **Create:**
  - Columns with their type, `NOT NULL`, collation, defaults (unnamed, so they can't collide with the source's names, which are unique per schema), identity (seed and increment) and computed columns.
  - Computed and `rowversion` columns are created but not copied.
  - The primary key is added after the rows, unnamed for the same reason.
- **Append:** columns are matched by name: the same one, or else the only one that differs in case. Where that one is computed, `rowversion` or a period column, SQL Server fills it. A column that couldn't hold every value of its source column unchanged refuses the copy. Computed and `rowversion` target columns are never written.
- **Rows** go with `SqlBulkCopy`, streamed from the source reader into the target, inside the target's transaction.
  - It keeps identity values (`KeepIdentity`) and NULLs (`KeepNulls`).
  - It checks constraints and fires triggers (`CheckConstraints`, `FireTriggers`), as PostgreSQL's `COPY` does.
  - SQL Server moves the identity's current value past the copied values by itself.
  - Before the commit the rows sent, arrived and inserted are counted and must agree. SqlBulkCopy changes some values without an error; those are refused (listed in [api.md](../api.md#copying-a-sql-server-table)).
  - Progress, Stop and "nothing is written unless everything is" work as for PostgreSQL. Where that can't be promised (a trigger committed, the connection was lost during the commit, a stopped copy's trigger hadn't ended after 30 more seconds), the outcome is `Failed` with the code `OutcomeUnknown`.
  - `notes` in the outcome say what a new table lacks.
- **Limits:**
  - Names are at most 128 characters.
  - `TableCopyLimits.NameMaxLength` becomes 128, the larger of the two. Each provider checks its own limit (PostgreSQL's 63 bytes stays in its provider).
  - The request is checked against the target server type's limit (`TableCopyLimits.NameMaxLengthOf`), so PostgreSQL's 63 is still a `400`.
  - The UI uses the dialect's limit.

### Import CSV (2.8m)

- **Preview** needs no database and doesn't change.
- **The type list shows SQL Server's names:**

  | Import type | SQL Server type |
  |---|---|
  | Text | `nvarchar(max)` |
  | Integer | `int` |
  | BigInt | `bigint` |
  | Numeric | `decimal(38, 10)`, or with as many decimal places as the values need |
  | Boolean | `bit` |
  | Date | `date` |
  | Timestamp | `datetime2` |
  | TimestampTz | `datetimeoffset` |
  | Uuid | `uniqueidentifier` |
  | Jsonb | `nvarchar(max)`, not in the list: it would be there twice |

  The labels come from the dialect module.
- **No value is changed.** One that its column wouldn't hold exactly ends the import, with its line, its column and the reason: no rounding, no cut text, no character that the column's code page lacks, no date read by the login's language. A new number column also refuses a leading 0 (`007`), which a type guessed from the first rows would lose. The rules are those of Edit Data (2.8k), listed in [api.md](../api.md#importing-into-sql-server).
- **Import:**
  1. While the file arrives, the app reads every value and stops at the first that doesn't fit: `Line 4, column amount: <reason>`, as for PostgreSQL. The rows go with `SqlBulkCopy` into temporary staging tables of text columns, with their number.
  2. When the whole file is there, one transaction makes the table (or takes the existing one), and one `INSERT … SELECT` converts the rows on the server, by the same expressions as the script.
  - Why staging tables: `SqlBulkCopy` converts text to the column types in .NET, by .NET's rules. And the user's table isn't locked while the file is uploaded.
  - Triggers run, once for all rows, as for any `INSERT`; the transaction is guarded as Edit Data's is, and its marker also finds a trigger that nobody looked for (made during the upload, of the server, or hidden from the login) and says "it isn't known whether the rows are there". Constraint errors have SQL Server's message, without a line.
  - The writing transaction waits at most 30 seconds for a lock (`SET LOCK_TIMEOUT`, taken off again at the end): the dialog has no Stop then.
- **Booleans:** the values PostgreSQL accepts (`true`/`false`, `yes`/`no`, `t`/`f`, `y`/`n`, `on`/`off`, `1`/`0`, any case) become `1`/`0` for a `bit` column. That way both servers read a file's booleans alike.
- **Limits:** names of at most 128 characters; at most 1,024 columns, SQL Server's per-table limit.
  - The shared limits stay the larger of the two, and each provider checks its own.
  - The UI uses the dialect's limits.
- **The script** uses `INSERT … VALUES` with `N'…'` literals, 100 rows a statement, in one transaction that rolls back on any error.

### AI assistant (2.8a)

- **The prompts name the connection's database type:** "The database is Microsoft SQL Server; write T-SQL" or the PostgreSQL text as today. The Fix prompt says "the SQL Server error".
- The answer parser already takes any language word after the opening fence (` ```tsql `).
- **The schema text** starts with `default schemas: sales, dbo` for SQL Server, in place of PostgreSQL's `search_path: …` (2.8g). The rest is the same: tables, views, columns and types, never rows.
- **SQL Server's assistant answers from 2.8g.** The assistant reads the completion schema, so SQL Server declares `Assistant` together with `Autocomplete` (decision 12); until then Ask AI and Suggest a fix are hidden for its tabs.

### Sample database and Compose (2.8e)

- **A second sample database, `sample-db-mssql`:** SQL Server 2022 with Sakila and `demo.measurements` (a million rows, from `GENERATE_SERIES`: the same rows as PostgreSQL's, in SQL Server's nearest types), in the database `sakila`.
  - **Sakila's SQL Server port** comes from [jOOQ/sakila](https://github.com/jOOQ/sakila), commit `ca41f9e` (the last that changed `sql-server-sakila-db`). Licence: BSD-2-Clause for the repository, "License: BSD, Copyright DB Software Laboratory" in the port itself; Sakila was made by Mike Hillyer at MySQL AB under the BSD licence. 16 tables and 5 views, no procedures or functions. The image build downloads the two files and checks their SHA-256, as it does Pagila's; nothing of Sakila is in the repository, and NOTICE says where it comes from.
  - SQL Server's image has no init-script folder like PostgreSQL's. A one-shot service, `sample-db-mssql-load`, runs the same image with `sqlcmd` and loads the scripts once: it runs at every `up` and stops at once when a marker in `sakila`, written last, says the data is there. The server's healthcheck reports healthy only once that marker exists; the loader waits for the server by retrying.
  - The login `sample` (password `sample`) owns `sakila`, as `sample` owns `pagila`; `sa`'s password is `MDBNAV_MSSQL_SA_PASSWORD`.
  - The port is published on `127.0.0.1` only (`MDBNAV_MSSQL_PORT`, default 1433), so the app run outside Docker reaches it too.
- **It is in a Compose profile, `mssql`, so the plain `docker compose up` doesn't need 2 GB more memory:** `docker compose --profile mssql up` starts it as well. The public demo's setup starts it with `COMPOSE_PROFILES=mssql` in `.env` (next section).
- The README explains how to connect to it.
- CI builds and starts it and checks the row counts of `dbo.film` and `demo.measurements`.

### The public demo (2.8n)

- **The same two services as above, changed by `compose.demo.yaml`:** Express, 1,400 MB for SQL Server in a container of 2 GB and one CPU, no published port, the demo's internal network. On with `COMPOSE_PROFILES=mssql`, which also sets `Demo:SqlServerConnection`, so the app offers the sample exactly when it runs.
- **With `DEMO_READER_PASSWORD` set, the loader ends with `demo/lock-down.sql` instead of the login `sample`:** the contained user `demo_reader` (read, definitions, plans), `sakila` read-only, `tempdb` capped, one CPU per query, statements logged with Extended Events, errors that any query can cause kept out of the error log (it has no size limit), and `sa` switched off at the very end.
- **A guest's session opens both samples, PostgreSQL first.** If SQL Server doesn't answer, the guest sees a message and works with PostgreSQL.
- **`deploy/update.sh` stops SQL Server while it builds** and waits for it at the end.
- What protects it: [security.md](../security.md#public-demo); running it: [hosting.md](../hosting.md#13-ms-sql-server).

## Contract changes

All of these are additive for existing clients, except the meaning of `resultSetIndex`, which the UI is changed for in the same step (2.8a).

| Where | Change | Step |
|---|---|---|
| Hub `BatchCommandResult` | New field `statementIndex`. `resultSetIndex` counts the result sets of a run from 0 without gaps (no longer equal to the statement's index); `id` stays `{executionId}_{resultSetIndex}`. The UI finds a statement's tabs by `statementIndex`. | 2.8a |
| `QueryBatch` (Abstractions) | New `StatementIndex`. | 2.8a |
| `POST databaseConnection/connect`, `reconnect`, `demo/connect`, `demo/reconnect` | The result gains `features: string[]`. | 2.8a |
| `IDatabaseProvider` | New `Features` (`DatabaseFeature` values; the same names). | 2.8a |
| `IDatabaseErrorDescriber` | New `IsCancellation(Exception)`. Each provider registers an `IProviderErrorDescriber` (adds `Recognises(Exception)`); the app resolves `DatabaseErrorDescribers` (Abstractions), which asks them. | 2.8a |
| `IDatabaseClient` | New `ServerType` (the assistant names the database type by it). | 2.8a |
| `serverActivity/cancel`, any endpoint of an undeclared feature | `400` "Not available for MS SQL Server." (`FeatureNotAvailableException`, a `NotSupportedException`); a run or a table copy reports it as a failed run over the hub, with that message. | 2.8a |
| `CutCellText` | Moved from the PostgreSQL provider to `Providers.Abstractions`; behaviour unchanged. | 2.8c |
| `GET serverActivity/sessions` | The result gains `missingPermission`, and a session `sessionKey`. Both are `null` on PostgreSQL. `IActivityReader.GetSessions` returns `ServerSessions`. | 2.8j |
| `POST serverActivity/terminate` | The body gains `sessionKey` (at most 50 characters): required for SQL Server, ignored for PostgreSQL. | 2.8j |
| `POST tableData/rows` | The result gains `readOnlyReason` (`null` on PostgreSQL); `readOnly` can also be `Hidden` or `Unsupported`. | 2.8k |
| `POST tableData/apply` | The result gains `mayBeSaved` (on PostgreSQL `true` only when the connection is lost during the commit, since the fixes after 2.8k). | 2.8k |
| `TableCopyLimits.NameMaxLength` | 63 → 128; `NameMaxLengthOf` gives the target server type's (63, 128); providers check their own limit. `IDatabaseConnector` gains `ServerTypeOf`. | 2.8l |
| `TableCopyFinished` | Gains `notes` (empty on PostgreSQL) and the `errorCode` `OutcomeUnknown`. | 2.8l |
| `CsvImportLimits` | Names 63 → 128; providers check their own name and column limits. `outcomeUnknown` in the answer. | 2.8m |
| `GET auth/settings` | `demo` gains `sqlServerConnectionName` (`null` without an MS SQL Server sample). | 2.8n |
| `POST demo/connect`, `demo/reconnect` | New optional query parameter `sqlServer` (default `false`: unchanged). | 2.8n |
| Assistant prompts | By server type. | 2.8a |

`docs/api.md` describes each change in the step that makes it, and says where SQL Server differs (splitting at `GO`, the error place being a line, no cancel in server activity).

## Testing

- **Unit tests,** in a new project `tests/MDBNavigator.Providers.SqlServer.Tests` (no Docker), mirroring the PostgreSQL provider's tests:
  - the `GO` splitter and statement rules;
  - cell values;
  - the error describer (message, classification by number, line to offset);
  - literals and quoting;
  - script templates;
  - the copy and import SQL builders.
- **API smoke tests,** in `tests/MDBNavigator.API.Tests`:
  - One collection, `SqlServerCollection`, with a `SqlServerAppFixture` that starts SQL Server 2022 with Testcontainers and creates the same objects as the PostgreSQL fixture:
    - a table `smoke_items`;
    - a view;
    - a function;
    - a procedure;
    - a schema and table whose names need quoting, including a `]`.
  - Each step adds `SqlServer<Feature>Tests` mirroring the PostgreSQL test class of the same feature, so a reader can compare the two server types test by test.
  - The PostgreSQL tests stay unchanged.
- **Architecture tests:**
  - the new projects in the reference table;
  - `Microsoft.Data.SqlClient` added to the packages forbidden in pure projects.
- **UI unit tests** (Vitest) for every new pure part:
  - `sqlDialect.ts`;
  - T-SQL quoting and the cursor-context reader;
  - the showplan XML parser;
  - the feature lists.
- **CI:** the backend job runs the SQL Server tests too; the GitHub runner has Docker and room for the container. The image job builds and starts the SQL Server sample and checks its row counts. The accessibility scan stays on PostgreSQL.
- **By hand and by script:** each UI step ends with a scripted browser check against the Compose SQL Server (after 2.8e) or the test container, in the way the owner runs the app (`https` profile, Vite on 3000).

## Steps

Each step ends with a working app, green tests and its docs updated. One commit per step on `2.8-sql-server`. Sizes: S (a few hours), M (a day).

| Step | Contents | Size | Needs |
|---|---|---|---|
| **2.8a** Groundwork | No SQL Server code yet.<br>• result sets numbered per run with `statementIndex`;<br>• provider features in the connect result and in the UI;<br>• the Copy Table target list by server type;<br>• one describer per provider, with `IsCancellation`;<br>• `sqlDialect.ts` (PostgreSQL only for now);<br>• assistant prompts by server type;<br>• the reconnect dialog for any server type.<br>PostgreSQL behaves exactly as before. | M | – |
| **2.8b** Connect and tree | The provider project, connect, databases, tables, views, procedures, functions, table definition.<br>Test project, SQL Server fixture, CI, architecture rows.<br>"MS SQL Server" in the connect dialog, port 1433.<br>Licence exception in CLAUDE.md and `Directory.Packages.props`. | M | 2.8a |
| **2.8c** Run scripts | `GO` splitter, streaming, several result sets per batch, cell values, the row, byte and run limits, Stop.<br>`CutCellText` to Abstractions. | M | 2.8b |
| **2.8d** Errors, messages, editor | Error describer (message, place, classification); `PRINT`/`RAISERROR` as notices.<br>The T-SQL editor language for SQL Server tabs. | M | 2.8c |
| **2.8e** Sample database | `sample-db-mssql` with Sakila and `demo.measurements`, the `mssql` Compose profile, CI builds and starts it. | S–M | 2.8b |
| **2.8f** Scripts | Script generator and templates; `dbo` as the default schema. | M | 2.8c |
| **2.8g** Autocomplete | Completion schema; the T-SQL cursor-context reader and `[ ]` quoting. Declares `Autocomplete` and `Assistant`. | M | 2.8d |
| **2.8h** ER diagram | Diagram tables and foreign keys. | S | 2.8b |
| **2.8i** Plan viewer | Showplan XML, Explain and Explain Analyze; the UI's showplan parser. | M | 2.8d |
| **2.8j** Server activity | Sessions, locks, table sizes, End session; no Cancel. | M | 2.8c |
| **2.8k** Edit data | Rows as text, filter, review script, apply with the concurrency check. | M | 2.8c |
| **2.8l** Copy a table | SQL Server to SQL Server with `SqlBulkCopy`; name limits per provider. | M | 2.8f, 2.8g |
| **2.8m** Import CSV | Staging table and server-side conversion, failing line and column, SQL Server type labels, limits per provider. | M | 2.8l |
| **2.8n** Public demo | SQL Server Express in the demo's Compose setup, switched on by `COMPOSE_PROFILES` (decision 7): a read-only user, limits, guard (the demo runs in `AllowList`, which lets its own SQL Server in: decision 8a), the second connection for guests. | M | all |

The order puts what a user needs first (connect, run, see errors) and what reuses earlier parts later. Once 2.8e is built, the owner can try every later step on Sakila.

## How the steps are built

Every step goes through the same pipeline, run by agents, one step at a time:

1. **Plan.** An Opus agent writes `docs/plans/2.8x-<topic>.md` from this spec and the code as it then is, with the 8 sections CLAUDE.md asks for. It makes every design decision the step needs, and names the PostgreSQL file each new file mirrors.
2. **Plan review.** A second agent, which hasn't seen the planner's reasoning, checks the plan against this spec, CLAUDE.md and the code:
   - Is everything the step needs decided?
   - Does anything break a project rule?
   - Do the contracts match the code?
   - Will the verification prove the step works?

   The planner fixes what it finds. The plan keeps a short "Review" section: each finding and what was done.
3. **Build.** A Sonnet agent implements the plan. If the plan is missing something or wrong, it stops and asks the planner. It doesn't improvise.
4. **Check.** An agent runs the plan's Verification commands and reports their output.
5. **Code review.** A fresh agent reviews the diff against the plan, this spec and CLAUDE.md. The builder fixes what it finds; the checks run again.
6. **Commit.** The step is committed on `2.8-sql-server`, with the plan's "Changed while building" section filled in and the step's docs updated.

**A step stops and waits for the owner** when:
- a question touches this spec;
- a check still fails after two rounds of fixes;
- a PostgreSQL test would have to change;
- the step is 2.8n.

The owner then gets a written summary: what is done, what is open, and the question.

## Risks

| Risk | What we do |
|---|---|
| A SQL Server container per test run is slow (about 2 GB, 20–40 s to start). | One container for all SQL Server tests (decision 17). |
| The driver's transitive packages bring a licence we don't allow, or a lot of image size. | 2.8b lists them before adding the package. Azure authentication packages are left out if the driver allows it. |
| Info messages and rows arrive in a different order than they were produced. `PRINT` is buffered by the server. | Documented, as SSMS users know it. `RAISERROR … WITH NOWAIT` for progress. |
| Statement-level errors let a batch go on in the server after an error. | Decision 16; documented. The run still ends `Failed` after the batch. |
| Autocomplete without a T-SQL parser is less precise than PostgreSQL's. | The context reader covers the common cases (after `FROM`/`JOIN`, after `alias.`), with unit tests for each. A parser is a later improvement. |
| Different text forms between the grid, edit data and the concurrency check would break the check. | One text form per type, with round-trip tests (2.8k). |
| Showplan XML for a large batch exceeds the row byte limit. | Refused with the size, as PostgreSQL's plan is. |
| The owner's machine and CI need about 2 GB more for SQL Server. | The Compose profile; CI runners have the room. |
| SQL Server's routing (a login answered with "go on to this other server") sends a connection past the guard's address check, into the server's own network. | Decision 8a: refused in `Public` mode, before anything is sent; `AllowList` lets in only servers the administrator trusts. Unit and API tests (2.8b). |

## Later

Not in 2.8, and possible afterwards:
- `GO n`;
- a T-SQL parser for autocomplete;
- Windows and Entra ID sign-in;
- named instances;
- "Copy a table across database types", which is already on the roadmap;
- the editor language of a tab whose connection is gone: `sqlDialect` falls back to PostgreSQL's for no server type, so a SQL Server tab without its connection gets `pgsql`, and its PostgreSQL grammar may log errors on `GO` lines in the browser's console (found in 2.8d's review). Remembering the tab's last server type would fix it.

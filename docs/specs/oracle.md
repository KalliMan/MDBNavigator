# Oracle Database support

What MDBNavigator does with an Oracle connection, and how the work is cut into steps. This covers roadmap step **2.21** (2.21a–2.21m). Each step gets its own plan in `docs/plans/2.21x-*.md`, written just before it is built; this spec is what every plan must agree with. A plan that needs to change something here says so in its Decisions section, and the spec is changed in the same step.

Status: written 2026-12-31. 2.21a to 2.21m are built.

**How sure the facts are.** A trial on 2026-12-31 ran Oracle's .NET driver against two real servers ([what was tried](#what-was-tried)); its facts are marked *tried*. The rest comes from what is generally known of Oracle and from this project's own providers, and wasn't run. A point marked **(check)** must be settled by the plan of its step, on both test servers, before it decides anything.

- [Goals](#goals) and [non-goals](#non-goals)
- [What was tried](#what-was-tried)
- [Decisions](#decisions)
- [Behaviour by feature](#behaviour-by-feature)
- [Contract changes](#contract-changes)
- [Testing](#testing)
- [Steps](#steps) and [how they are built](#how-the-steps-are-built)
- [Risks](#risks)
- [Later](#later)

## Goals

- **Everything MDBNavigator does for PostgreSQL also works for Oracle**: connect and browse, scripts, runs with limits and Stop, errors and messages, autocomplete, the assistant, the ER diagram, the plan viewer, server activity, edit data, import, copying tables, also from and to other database types, and Convert to….
- **It feels native to someone who uses SQL Developer:** `/` ends a PL/SQL block, `DBMS_OUTPUT` appears in the messages, names in capitals stay without quotes, packages are in the tree.
- **A stopped statement is never saved behind the user's back** (decision 4).
- **Using the app never costs anyone an Oracle licence** (decision 13).
- **The other servers' behaviour does not change.** Their tests pass unchanged after every step.

## Non-goals

- **The public demo.** It has no Oracle, and guests can't connect to one (decision 2).
- Sign-in with anything but a user name and password: no wallet, client certificate, Kerberos, operating system or cloud token, and no `AS SYSDBA`.
- Names from `tnsnames.ora` or a directory server, and connecting by SID. A connection is a host, a port (default 1521) and a service name.
- SQL\*Plus as such: files (`@script`), `&` variables, `SPOOL`, formatting. A few of its lines are understood ([Running scripts](#running-scripts-221b)).
- Creating, renaming and dropping "databases" (2.20). In Oracle that is creating a user, with a password, quotas and rights.
- Sequences, synonyms, triggers, types, materialized views' own properties, jobs and users in the tree ([Later](#later)).

## What was tried

On 2026-12-31, with `Oracle.ManagedDataAccess.Core` 23.26.401 on .NET 10, against Oracle Free 23.26.4 and Oracle XE 21.3 in Docker. Stop was tried from Windows and from the app's Linux base image, the locked row on XE only from Windows. Both servers gave the same results, except where one is named.

| Question | Result |
|---|---|
| Can a server send the driver on to another address? | **Yes.** A false listener answered with a redirect, and the driver connected to the other address and sent data there. No setting against it was found in its public API. |
| Does Stop work? | A heavy query, fetching rows and a large update: ended in under 0.4 s; a PL/SQL loop: in under 1 s. The connection could be used afterwards, and none of the update's rows were changed. |
| Where doesn't it? | **An update that waits for a row another session has locked**, and `DBMS_SESSION.SLEEP`. Cancelling made no difference, nor did the driver's time limit (tried with the sleep) or `DisableOOB` on or off (tried with the locked row on Oracle Free). Closing the connection waits as well. |
| What becomes of that update? | **With the driver's own autocommit it was saved as soon as the other session let go.** In a transaction that is never committed, it wasn't. |
| What does end it? | `ALTER SYSTEM CANCEL SQL` in about 25 ms and `ALTER SYSTEM KILL SESSION` in about 3 ms (it answers `ORA-00031`, which is no failure). An ordinary user gets `ORA-01031` for both, and can't read `V$SESSION`. |
| How does a stopped run end? | With `ORA-01013`, or `ORA-00604` with `ORA-01013` inside it. The driver's time limit gives the same error as Stop. |
| Certificates | An untrusted one is refused, also with the name check off. By IP address the driver compares the certificate with the address, so a right one fails; without the name check it is accepted; with the expected owner (`SSL_SERVER_CERT_DN`) the right owner is accepted and a wrong one refused. Tried with a real `TCPS` listener for 2.21a. The trusted authority came from `SSL_CERT_FILE`. |
| What stays in a pooled connection? | The current schema of its last user, so the app sets it every time, also to the user's own. |
| Does the driver notice a cancelled connect? | No: it waited 10 seconds for a silent address. The app stops waiting by itself. |
| Native encryption | Off by default. With the client's setting `requested` or `required` it was on, without any change on the server. |
| Values | `GetValue` fails for `NUMBER` with many digits, for dates before year 1 and for intervals with nine decimals, and cuts a timestamp to seven. The driver's own types (`GetOracleValue`) hold all of them exactly. |
| Large results | 200,000 rows of 200 characters in 0.5 s, with 19 MB of managed memory. Of a 9.6 MB CLOB and BLOB the first 1,000 can be read alone, with about 20 KB allocated. |
| Errors | `ParseErrorOffset` gives the place, from 0, **counted in bytes of the server's character set** (settled in 2.21c). A block's errors name line and column. `CREATE PROCEDURE` with a mistake succeeds and gives the notice `ORA-24344`; the mistakes are in the catalog. |
| A `;` after a query | Refused by XE 21 (`ORA-00933`), accepted by Oracle Free 23. |
| A typed `ROLLBACK` | Without a transaction of the driver it undoes nothing, because everything was saved already. Inside one, typed `SAVEPOINT`, `ROLLBACK TO` and `COMMIT` work as written. |
| Memory | Each server used about 2.6 GB after its start, on a PC with 16 GB for Docker. |

## Decisions

Decisions 1–5 are the owner's (2026-12-31). Decisions 6 onwards are the planner's; the owner reviews them with this spec.

### The owner's

1. **All of it is planned, with a stop after 2.21f.** After autocomplete and the assistant the owner reviews what is there, and may release it, before the rest is built.

2. **Oracle isn't in the public demo, and is switched off there.** Oracle asks for 2 GB of memory and took 2.6 GB in the trial, and the demo's server has 4 GB in all. So that nobody gets to it another way, this holds at every level:
   - the server refuses a guest's connect and reconnect with `403`, as it does for SQLite, from the first step that can connect (2.21a);
   - the connect dialog doesn't offer it to guests, and `Demo:` has no setting for an Oracle sample;
   - `compose.demo.yaml` builds the app **without the driver** (decision 3) and takes the Oracle sample out, so `COMPOSE_PROFILES=oracle` starts nothing there; CI checks both.

3. **Oracle's driver may be in the app's image: a fifth exception to the licence rule.** [Oracle.ManagedDataAccess.Core](https://www.nuget.org/packages/Oracle.ManagedDataAccess.Core) isn't open source, and no open-source driver for .NET was found. Its licence (Oracle Free Distribution, Hosting, and Use Terms and Conditions, version 1.0) allows passing the unmodified driver on, also inside a product that costs money. Its conditions, and what we do:

   | Condition | What we do |
   |---|---|
   | A copy of the licence goes with it | The package's `LICENSE.txt` and `info.txt` (the notices of what is inside it) are inside `THIRD-PARTY-NOTICES.txt`, which is in the image; there are no separate files |
   | No extra fee for the driver | Nothing to do now. A later paid edition must not charge for Oracle support as such without looking at this again |
   | Unmodified | The DLL is copied as it is: no trimming, no merging into one file |
   | No decompiling | Nobody working on this decompiles the driver, agents included. Its behaviour is found out by trying it |
   | Export rules | Named in `docs/releasing.md` |

   - **A build switch leaves it out:** the MSBuild property `IncludeOracle` (default `true`) and the Docker build argument `INCLUDE_ORACLE`. Without it the image has only open-source packages, the connect dialog doesn't offer Oracle, and a connect gets a message that this build has no Oracle support.
   - The notices tool gets an exception for this one package by its name, not for a licence, so no other package slips through.

4. **Each statement that succeeds is saved, but never by the driver.** Users of the app expect a statement to be saved when it has run, as with the other servers. Oracle's users expect `COMMIT` and `ROLLBACK` to mean something. Both hold:
   - **Normally** the app runs each statement in a transaction of its own and commits it after the server has said that it succeeded. If the statement fails or is stopped, it is never committed. The driver's autocommit is off, and the app commits when the driver says that a transaction is open (*tried*).
   - **A script with a `COMMIT`, `ROLLBACK`, `SAVEPOINT` or `SET TRANSACTION` of its own** (as a statement, not inside a PL/SQL block) runs as one transaction from its first statement. What isn't committed when the script ends, fails or is stopped is rolled back, and a message says so.
   - The driver's autocommit is never used, also not for the app's own statements: with it, a stopped update was saved after all (*tried*).
   - What the app can't change: a statement such as `CREATE TABLE` commits everything before it, and a PL/SQL block can commit by itself; also a `CREATE TABLE` that then fails. The docs say so.

5. **Built by agents, committed on a branch.** Each finished step is committed on `2.21-oracle`, one commit per step, never on `master` and never pushed. From time to time `master` is merged into it. The owner reviews, and merges the branch into `master` at the end, after 2.21m.

### The planner's

6. **Supported servers: Oracle Database 19c and later**, which is also what Oracle documents for the driver. Tests run on Oracle Free 23.26 and on XE 21. **19c itself isn't tested**, because no free image of it is known; the docs say this. So nothing that came after 19c may be used without asking for the version: `BOOLEAN` and `IF EXISTS` (23), the `JSON` type (21), a `SELECT` without `FROM` (23). Everything that depends on the version asks one small class, `OracleServerInfo`.

7. **A schema is shown as a database**, as for MySQL (`hasSchemas: false`).
   - A server can have hundreds of schemas with thousands of tables each. This way the tree, autocomplete and the diagram load one at a time.
   - Opening one runs `ALTER SESSION SET CURRENT_SCHEMA`, so names without a schema work there. It gives the user no additional rights.
   - The API gives the schema's name as the schema of every object, so no contract changes. Generated scripts name objects without it.
   - The other way, the service as the database with schemas inside, is closer to Oracle's own words, but would load every schema at once and always show a list with one database.

8. **The connect form's Database field is the service name, and is required.** It is labelled "Service name", for example `FREEPDB1`.
   - A saved connection keeps it in `DatabaseName`, so the app's own database needs no migration.
   - Today [DatabaseConnector](../../src/Modules/Connections/MDBNavigator.Connections.Application/DatabaseConnector.cs) opens the connection's `DatabaseName` when a request names no database. For Oracle that would take the service for a schema. A new `ServerTypes.DatabaseIsService` decides: the provider then gets no database and opens the user's own schema. The connect result names that schema as the one to open first, in the field `openDatabaseName`.

9. **The connection guard's `Public` mode refuses Oracle; `AllowList` and `Off` allow it**, exactly as for SQL Server ([its decision 8a](sql-server.md#decisions)) and for the same reason: the server can send the driver on to an address that the guard never sees (*tried*). An allow-listed server is one the administrator trusts, redirects included.

10. **The app writes the whole connect descriptor itself.** The driver also accepts names it looks up in files, directory servers and cloud services, so what the user types never reaches `Data Source` as it is.

    | Part | Value | Why |
    |---|---|---|
    | `ADDRESS` | the checked addresses from `IConnectionGuard`, in order, never the host's name | As for every provider. `ADDRESS_LIST` goes on to the next address when the first is dead, and IPv6 works without brackets (*tried*) |
    | `SERVICE_NAME` | only letters, digits and `. _ - $ #`; anything else is a `400` | A bracket in it could add another address to the descriptor |
    | `RETRY_COUNT` | 0, with a connect timeout | |
    | Sign-in methods | password only; none of the operating system's or Kerberos | A false server could otherwise ask for the account the app runs as |
    | `Enlist`, `HA Events`, `Load Balancing`, `Self Tuning`, `Application Continuity` | off | Each opens connections or runs things that nobody asked for |
    | Settings from files or the environment (`sqlnet.ora`, `TNS_ADMIN`) | must not change any of this | A `sqlnet.ora` in `TNS_ADMIN` that said otherwise changed nothing (*tried*) |

    A connection that ran a script is closed, not pooled, since a script can change its session. The other connections may be pooled; the current schema is set each time one is opened.

11. **Encryption uses the three modes that exist, `prefer`, `require` and `verify-full`,** so `ConnectionEncryption` needs no change. Oracle has two different kinds of encryption, and the connect dialog names them by what they do:

    | Mode | Shown as | What happens |
    |---|---|---|
    | `prefer` (default) | Preferred | Oracle's native encryption, asked for by the app; plain when the server refuses it. The server isn't checked. |
    | `require` | Required | The same, but without it there is no connection. The app also reads from the driver that it is on. |
    | `verify-full` | TLS, certificate checked | `TCPS`, usually on port 2484. The certificate must be trusted and for the host name the user typed. |

    - TLS with an unchecked certificate isn't offered: the driver refuses an untrusted one even with its name check off (*tried*). A private authority works through `/app/ca-certificates`, as for the other servers.
    - The app connects by address, and the driver then can't compare the host name. So before the driver connects, **the app opens a TLS connection of its own to the same address**, checks chain and host name as the other providers do, and reads the certificate's owner. The driver gets that owner as the only one it may accept, and checks the chain itself.
    - Known limit, for `docs/security.md`: the driver accepts another certificate with the same owner from a trusted authority.
    - *Tried* against a real `TCPS` listener: the whole way works. The owner is .NET's `certificate.Subject`, given as the property `SSLServerCertDN`; inside the descriptor an owner with quotes or brackets is a syntax error (`ORA-00303`), as the property commas, quotes, brackets and umlauts work. When a certificate is renewed with another owner while the app runs, the driver refuses with `ORA-29003`, and the app looks at the certificate again and connects.
    - Known limit, not tried: a service that chooses its server by the host name in the TLS greeting (some cloud databases) doesn't get it from the driver, because the driver is given an address, so `verify-full` may fail there.

12. **Every session starts the same**, whatever the app's machine or the server's defaults are: English messages, `.` as the decimal sign, dates as `YYYY-MM-DD HH24:MI:SS`, timestamps in the same form, the Gregorian calendar, and UTC as the session's time zone. Otherwise `TO_CHAR` without a format, and a date typed as text, would mean something else on each installation. `SYSDATE` stays the server's. A script can change all of it for its own run.

13. **The app never reads what needs a paid Oracle option or pack.** Reading such a view counts as using the pack, and the customer may have to pay for it. Forbidden are Active Session History (`V$ACTIVE_SESSION_HISTORY`, `X$ASH`), the workload repository (`DBA_HIST_…`, `DBMS_WORKLOAD_REPOSITORY`), SQL Monitor (`V$SQL_MONITOR`, `V$SQL_PLAN_MONITOR`, `DBMS_SQL_MONITOR`), the advisors (`DBMS_SQLTUNE`, `DBMS_AUTO_SQLTUNE`, `DBMS_ADVISOR`, `DBMS_ADDM`, `DBA_ADDM_…`, `DBA_ADVISOR_…`), and what else Oracle's licensing guides for 19c, 21c and 26ai (23's new name) name under the Diagnostics Pack, the Tuning Pack and Real Application Testing (`DBMS_PERF`, `DBMS_UMF` and others). Tables the app makes have no partitions and no compression. The whole list is in `OracleForbiddenViewsTests`, which looks for these names in the provider's source; it was checked against the three guides on 2027-01-01. The assistant is told not to suggest them. What a user types is their own affair.

14. **Values are read only through the driver's own types** (`GetOracleValue` and its relatives), never as .NET's `decimal`, `DateTime` or `TimeSpan` (*tried*, [above](#what-was-tried)). Of a CLOB or BLOB longer than the limit only the beginning or the size is read. A `LONG` must be asked for with its limit before the query (*tried*).

15. **An empty text is NULL.** Oracle makes no difference, so the app shows NULL, and says so where a user could lose something: Edit Data, import, and a copy from another database type.

16. **Names are written as Oracle's users write them.** A name of capitals, digits, `_`, `$` and `#` that begins with a letter and isn't one of the 172 words that need quotes somewhere (*tried*; `OracleWords`, more than the reserved ones) stays as it is (`FILM`); every other one is quoted (`"Film"`). One class quotes, `OracleIdentifier`, and nothing else does. A name may have 128 bytes; a server that keeps to 30 (its `COMPATIBLE` setting) is asked.

17. **New tables are filled under a temporary name**, as for MySQL ([its decision 13](mysql.md#decisions)), because `CREATE TABLE` commits and can't be rolled back: check the name and the rights, create `MDBNAVIGATOR_<random>`, fill it, rename it. On an error or Stop it is dropped with `PURGE`, so nothing stays in the recycle bin. If that fails too, the message names the table that stayed.

18. **No direct-path loading.** `OracleBulkCopy` is fast, but it goes past triggers and locks the table; what it does to a transaction isn't clear. Copy and import send many rows per statement with array binding, inside transactions of ours.

19. **Each feature is declared in the step that builds it**, so the UI never offers a half-built one.

## Behaviour by feature

Where nothing is said, Oracle behaves as PostgreSQL does in `docs/api.md`.

### Connect and tree (2.21a)

- **Connect dialog:** "Oracle", port 1521, the service name (decision 8), encryption (decision 11). It isn't there for demo guests, and not in a build without the driver.
- **Messages that help:** a wrong service name (`ORA-12514`), a wrong password (`ORA-01017`), a locked account (`ORA-28000`), an expired password (`ORA-28001`, which the app can't change).
- **Databases:** the user's own schema first, then those with at least one object the user may see, by name. Oracle's own (`ORACLE_MAINTAINED`) are left out unless the user signed in as one. A server can have many accounts that own nothing, so `ALL_USERS` alone won't do. A user who is one of Oracle's own, such as `SYSTEM`, sees their own schema and the users' ones, not Oracle's others. The query took 0.1 s on 400 schemas and 2,400 tables (*tried*).
- **Tables** without those in the recycle bin, without nested tables' storage and without a materialized view's own table; **views** include materialized views; **procedures** and **functions** are those outside packages. **Packages** have a folder of their own (2.21e).
- **Table definition:** columns with the type as Oracle writes it (`NUMBER(10,2)`, `VARCHAR2(50 CHAR)`), identity and virtual columns, indexes, and the primary key, unique, foreign key and check constraints. The check that Oracle makes for each `NOT NULL` isn't listed.
- Everything is read from the `ALL_…` views, which show each user what they may see, never from `DBA_…`. They are named with `SYS.`: a name without a schema is looked for in the opened one first, where its owner could have a view of the same name (found in 2.21e's review).

### Running scripts (2.21b)

- **The splitter:**

  | Text | Rule |
  |---|---|
  | SQL | Ends at `;`, which isn't sent: XE 21 refuses it (*tried*). |
  | PL/SQL: `DECLARE`, `BEGIN`, a label, `CREATE … PROCEDURE`, `FUNCTION`, `PACKAGE`, `TRIGGER`, `TYPE`, and a `WITH` that defines a function, also inside a `CREATE VIEW` or `INSERT` | Ends at a line with only `/`, or at the end of the text. Its `;` are part of it and are sent. In `CREATE … JAVA` and `CREATE MLE MODULE` the other language's quotes and comments aren't read. |
  | A line with only `/` | Ends the statement before it. After one that has already ended at its `;`, it does nothing. SQL\*Plus would run that statement a second time; a message says that the app didn't. |
  | `'…'`, `q'[…]'` with every kind of bracket, `N'…'`, `"…"`, `--`, `/* … */` | Never split inside. Hints (`/*+ … */`) are sent. |

- **Lines of SQL\*Plus** are common in scripts, so a few are understood: `EXEC` runs as a block, `PROMPT` writes a message, and `SET` options (not `SET TRANSACTION`, `ROLE` or `CONSTRAINTS`) and `SHOW ERRORS` are skipped with a message, as the app does what they are for, and `REM` without one. Any other (`@file`, `SPOOL`, `DEFINE`, `WHENEVER`), in its short forms too, and `@` and `!`, is refused before anything runs, with its line.
- **Saving:** decision 4. Whether a script has a transaction of its own is decided once, from its statements, before the first one runs.
- **A `:name`** in a statement is a placeholder for a value the app doesn't have; the message says to write the value itself. `:NEW` and `:OLD` in a trigger work (*tried*).
- **Result sets:** one per query, and one for each cursor that a block returns with `DBMS_SQL.RETURN_RESULT` (*tried*).
- **Stop** cancels the statement through the driver. That isn't always enough (*tried*), so:
  1. After 1.5 seconds without an end, the app tries `ALTER SYSTEM CANCEL SQL` over a second connection. Only users with that right have it; for the others this step is skipped without a word. It is sent only when that connection is on the same server, instance and container, and finds the run's session by its number and its `AUDSID`, which is different for each sign-in and which a session can ask without any right (*tried*). The serial number, which it can't ask, comes from there.
  2. After 10 seconds the app gives the connection up. The run ends, and its message says that the statement may still be waiting in the server, and that its changes won't be saved; for a PL/SQL block, that the block may save its own (`ChangesKeptException`); for a `CREATE` or `ALTER`, that its change stays if it still ends. For a block or a `CREATE` after uncommitted changes of the script's own transaction, the message adds that those are saved only if it commits. When the time limit for one statement ended it, the message begins with that.
  3. The connection given up is never committed. Closing it waits until the server is done (*tried*), so that happens in the background. Until then the run keeps its user's place (`IQueryRunner.ServerWork`, as for FerretDB), so nobody can pile up waiting statements. TCP keep-alive ends that wait when the server is gone without a word.
  4. A commit is never cancelled. If the server doesn't confirm it, the message says that it isn't known whether the changes were saved. The same when the connection is lost during a block or a `CREATE` of a script with its own transaction.
- **Stop or time limit** is decided by the app's own token, because the driver reports both alike.
- **At a result set's row limit** the reader is closed and the script goes on.

**Cell values** live in `OracleCellValue`, with unit tests, next to the others.

| Type | JSON | Category |
|---|---|---|
| `NUMBER(p)` with at most 9 digits and no decimals | number | Number |
| every other `NUMBER`, `FLOAT` | string, all digits | Number |
| `BINARY_FLOAT`, `BINARY_DOUBLE` | number; `NaN` and infinity as PostgreSQL's | Number |
| `BOOLEAN` (23) | true, false | as PostgreSQL's |
| `DATE` | `2026-01-22 15:19:01`, always with its time | DateTime |
| `TIMESTAMP` | `2026-01-22 15:19:01.123456789`, with the digits the column keeps | DateTime |
| `TIMESTAMP WITH TIME ZONE` | the same with the offset, or with the region's name when it was stored with one | DateTime |
| `TIMESTAMP WITH LOCAL TIME ZONE` | the same in the session's zone, UTC | DateTime |
| `INTERVAL` types | as Oracle writes them: `+005 04:03:02.123456789` | Other |
| `CHAR`, `VARCHAR2`, `NCHAR`, `NVARCHAR2`, `CLOB`, `NCLOB`, `LONG`, `ROWID` | string; a `LONG` beyond the limit is its beginning and `… [cut]`, without a size | Text |
| `XMLTYPE` | string | Text |
| `JSON` (21) | string | Json |
| `RAW`, `LONG RAW`, `BLOB` | hexadecimal digits, as Oracle writes them; a `LONG RAW` beyond the limit is `[too large to show]` | Binary |
| `VECTOR` (23) | its numbers as a JSON array | Other |
| `BFILE` | the directory's and the file's name, `[BFILE]` when the server doesn't tell the directory; the file is never read | Other |
| object types, nested tables, cursors as a column | the type's name in brackets, a cursor `[cursor]`; the driver can read past them (*tried*) | Other |

### Errors, messages, editor (2.21c)

- **The message** is Oracle's own, `ORA-00942: …`, without the web address the driver adds.
- **The place** of an error is `ParseErrorOffset`, turned from bytes of the server's character set into characters (*tried* with `AL32UTF8`, `UTF8`, `WE8MSWIN1252` and `JA16SJIS`; for East Asian sets only when nothing but ASCII comes before it). An error while a block runs has the line of the last `ORA-06512`, when that one has no name and the stack isn't cut (31 frames, *tried*). What isn't certain has no place.
- **A procedure, function, package, trigger, type or view with mistakes is still created,** and Oracle reports success. The app then reads `ALL_ERRORS` and shows each mistake as an error in the messages (at most 100 for one object), with its place in the script, and says that the object was created with errors. The run goes on. The same after `ALTER … COMPILE`.
- **`DBMS_OUTPUT`** is switched on for every run and read after each statement, so a long block's lines come at its end. At most 10,000 lines and 500,000 characters of a run are shown, and a message says when that was reached. Before a statement that asks for the session's last one (`DBMS_XPLAN.DISPLAY_CURSOR`) the app reads nothing; the lines come after it.
- **Stopped** is `ORA-01013`, also inside `ORA-00604`.
- **Lost connections** are recognised by their numbers (`ORA-03113`, `ORA-03114`, `ORA-03135`, `ORA-00028`, `ORA-01092`, `ORA-02396`, `ORA-02399`, and the driver's own), for the automatic reconnect.
- **The editor** gets a language of its own, `oracle`, written for Monaco as SQLite's is: Oracle's keywords, `q'[…]'`, hints and PL/SQL. No package the UI has brings one.

### Sample database (2.21d)

- `sample-db-oracle`: Oracle Free with Sakila in the schema `SAKILA`, and a million rows in `DEMO.MEASUREMENTS`, the same as the others'. Built from `docker/sample-db-oracle` on [gvenzl/oracle-free](https://hub.docker.com/r/gvenzl/oracle-free) (x86-64 and ARM), in the tag the tests use.
- The user is `SAKILA`, because in Oracle the owner of a schema is its user, with full rights on the rows of `DEMO.MEASUREMENTS`. `DEMO` has no password, so nobody signs in as it. `SYSTEM` is there for what an ordinary user can't see.
- Sakila is [jOOQ/sakila](https://github.com/jOOQ/sakila)'s Oracle port (BSD-2-Clause), commit `1ca8d3f`, checked by SHA-256: 16 tables, 5 views, 2 packages, 30 triggers, and no procedure or function outside a package. Its triggers are off during the load, so the rows keep their own dates; afterwards `film_text` is filled and the sequences go on after the highest number.
- A Compose profile, `oracle`, on port 1521 of `127.0.0.1` (`MDBNAV_ORACLE_PORT`). A plain `docker compose up` neither starts nor downloads it. The README says what it needs, about 3 GB of memory and 10 GB of disk, and that starting it accepts [Oracle's licence for the free edition](https://www.oracle.com/downloads/licenses/oracle-free-license.html).
- The big table gets its name last, and the health check looks for that name, as for MySQL. The image's own health check would be content with a half-loaded volume.
- `compose.demo.yaml` takes it out (decision 2).

### Scripts from the tree, and packages (2.21e)

| Script | Form |
|---|---|
| Select top 100 | `SELECT * FROM FILM FETCH FIRST 100 ROWS ONLY;` |
| Create script of a table | The server's own `DBMS_METADATA`, with indexes and comments, without storage clauses and without the open schema; another schema's name stays. Triggers are named, not made |
| Create script of a procedure, function or package | `CREATE OR REPLACE` with the text from `ALL_SOURCE`, and `/` after it. A package's has its specification and its body |
| Create script of a view | `CREATE OR REPLACE VIEW` with the columns' names and the text from `ALL_VIEWS`, then its comments and triggers, which Oracle drops when a view is replaced. A view of an object type and a JSON duality view: `DBMS_METADATA`'s |
| Create script of a materialized view | `DBMS_METADATA`'s, with its `DROP` as a comment above, because Oracle can't replace one |
| New table | With `GENERATED BY DEFAULT AS IDENTITY` and a primary key |
| Insert | All columns except virtual ones and identities that Oracle always fills |
| New procedure, function, view, package | Short templates, with `/` after PL/SQL |
| Drop | `DROP …;`, without `PURGE`: a dropped table can be brought back. A materialized view's is `DROP MATERIALIZED VIEW` |

- **Packages** are a new folder of the tree, with each package's create and drop scripts. Only Oracle has it.
- `DBMS_METADATA` gives another user's objects only to users with `SELECT_CATALOG_ROLE`, and a package's body needs more than `EXECUTE`. Without the right the script is a comment that names it.
- A text that the app's own splitter would cut elsewhere than Oracle does is returned as a comment.
- `DBMS_METADATA` is slow right after a server's start: 15 to 40 seconds for the first of each kind of table (with a LOB, partitioned, temporary) and the first materialized view (*tried*). These requests have a limit of 150 seconds.

### Autocomplete and the assistant (2.21f)

- The names of the open schema: tables, views, their columns, procedures, functions and packages. The text around the cursor is read by a small reader of our own, as for SQL Server and SQLite.
- Names are offered in the form of decision 16; the server says which ones need quotes (`namesInQuotes`), so the rule stays in one place. Unquoted names don't differ by case; quoted ones do.
- After a package's name and a dot come its public procedures and functions, in a query only the functions.
- The assistant's prompt names the server ("Oracle Database 19"), what that version doesn't have, that an empty text is NULL, and what it mustn't suggest (decision 13).

**Here the work stopped for the owner's review** (decision 1). It was on 2027-01-01, with nothing to change.

### ER diagram (2.21g)

- The tree's tables, and their foreign keys from `ALL_CONSTRAINTS` and `ALL_CONS_COLUMNS`, with the same caps. Every table's schema is the open one.
- A key needs both its ends. Left out are keys to other schemas, as for MySQL, to a view or a materialized view, to a table the user may not see, and keys on an attribute of an object column.
- What a key points to is looked up in the app, among the keys of the same tables: joining the two views a second time took about a second longer when the server saw the query first. On a schema with 1,200 tables of 27 columns a diagram of the first 200 took 0.15 to 0.25 s, and 2 to 3 s as the first one after the server's start (*tried*, Free and XE).
- The names of the tables are always sent as a list of 201, because the server parses the query anew for each length of the list, which took up to 1.5 s.

### Plan viewer (2.21h)

- **Explain** is `EXPLAIN PLAN`, which runs nothing. The plan column's type is a new `oracle-json`: the app's own JSON of steps, with its own parser into the shared plan model.
- **The plan goes into `SYS.PLAN_TABLE$`,** a temporary table that only the session sees and every user may write to, named in full (`INTO`), and is rolled back. A schema can have an old `PLAN_TABLE` of another form, and a plain `EXPLAIN PLAN` takes that one and fails (`ORA-02403`) (*tried*).
- **Explain Analyze takes only queries** (`analyzeReadOnly`), as for MySQL. The query runs to its end in a read-only transaction, with Oracle's statistics per step switched on for that connection, and the app then reads them from `V$SQL_PLAN_STATISTICS_ALL`. A function that commits in a transaction of its own can still write.
- **The rights it needs at least** are `SELECT` (or `READ`) on `SYS.V_$SESSION`, which says what the session ran last, and on `SYS.V_$SQL_PLAN_STATISTICS_ALL` (*tried*). `SELECT_CATALOG_ROLE` has both. The app asks for them before the query runs, and the message names them. Explain needs no right beyond `CREATE SESSION` and those on the tables; for a query on a view Oracle wants the right to the tables behind it too (`ORA-01039`).
- **None of it belongs to a paid pack:** Oracle's licensing guides for 19c and 23 name neither of the two views, nor `EXPLAIN PLAN` or `STATISTICS_LEVEL`, under the Diagnostics or the Tuning Pack (read 2027-01-01).
- **The query is described before it runs,** because the app must know which columns are cursors. Asked for the type of an object column, the driver asks the server, and that question would then be the session's last statement (*tried*).
- A parallel query's plan couldn't be tried: neither Free nor XE runs one.

### Server activity (2.21i)

Tried on Free 23.26 and XE 21 on 2027-01-01, except where a point says otherwise.

- **Sessions, who waits for whom, and locks** from `V$SESSION`, `V$TRANSACTION`, `V$LOCK` and `V$SQL`. An ordinary user can't read them: `missingPermission` then names `SELECT_CATALOG_ROLE`. `SELECT` on the four views alone is enough (*tried*).
- **A role counts from the next sign-in,** and the pool keeps a session as long as the view is refreshed. So when the user has a role that isn't on, the next request signs in again (*tried*).
- **On a cluster** the view shows the instance it is connected to, and says so; the app asks `DBMS_UTILITY.IS_CLUSTER_DATABASE`, which everybody may. That could not be tried: there was no cluster.
- **Cancel** is `ALTER SYSTEM CANCEL SQL` with the id of the running statement. Without the id, a session that runs nothing would have its next statement cancelled (*tried*); so such a session is left alone, and one between two statements, which has no id, is looked at again. A block's inner statements each have an id of their own, so a few are tried.
- **End session** is `ALTER SYSTEM KILL SESSION … IMMEDIATE`; "marked for kill" (`ORA-00031`) counts as done (*tried*). While a large transaction is undone, the session is listed as `rolling back`; it can leave the list a few seconds before the last rows are free (*tried*).
- **Both need the right `ALTER SYSTEM`,** also for one's own sessions (*tried*).
- **The session's key** is made from its number, serial number and sign-in time and the server's identity, and is checked on the same connection right before. The serial number is in the statement too, so the server refuses when the session has changed in between (`ORA-00026`, `ORA-00030`) (*tried*). A key of another server or instance gets a message of its own.
- **Table sizes** from the user's own segments, or from `DBA_SEGMENTS` for those who may read it. Otherwise they are estimates from the last statistics, and the view says so, with the number of tables that have none.
- **Only views outside the paid packs** (decision 13): Oracle's licensing guides for 19c, 21c and 26ai (23's new name) name none of those used here.
- **Limits:** of several holders of a table's lock Oracle names only one as the blocker. A session that waits to change an object's definition shows its blocker, but `V$LOCK` doesn't list that lock. The storage of tables in a table cluster isn't counted.

### Edit data (2.21j)

Tried on Free 23.26 and XE 21 on 2027-01-01, except where a point says otherwise.

- **Read-only tables:** without a primary key, or with a disabled one; external and temporary tables, materialized views, tables set to `READ ONLY`. Also when two of the loaded rows show the same key, or when a row's real key isn't the shown one, as with data redaction: a change would go to another row (*tried*). The server is asked about each loaded row by its `ROWID`, because a `WHERE` works with the real keys.
- **Read-only columns:** virtual ones, identities that Oracle always fills, `LONG`, `RAW`, `BLOB`, `BFILE`, `ROWID`, `UROWID`, `XMLTYPE`, `VECTOR`, object types.
- **An empty text is saved as NULL,** and the grid shows that before Apply. In a column that takes no NULL it is refused. An empty `CLOB` isn't NULL (*tried*), and stays as it is until it is changed.
- **A value the server would change without an error is refused** before anything runs (*each tried*): decimals that a `NUMBER(p,s)`, a `FLOAT` or a timestamp doesn't keep, more than about 38 digits, what a `BINARY_FLOAT` rounds or makes infinite, the days left out in October 1582, a time that comes twice in its region (the server is asked, because its table of the regions differs from that of other machines), a character that the server's character set doesn't have, and numbers that Oracle's JSON doesn't keep. Also a moment with a time zone that the driver couldn't read again.
- **A moment is always sent with a fraction of a second:** without one, Oracle reads the minus sign of `10:00:00 -05:00` as a separator and saves `+05:00`, without an error (*tried*).
- **Apply** is one transaction of at most 45 seconds.
  - A lock could make it wait where the app can't stop it. So the rows to change or delete are first locked with a time limit (`SELECT … FOR UPDATE WAIT 5`), and a row that somebody else holds gives a message instead of a wait. That limit doesn't count for a lock of the whole table (*tried*), so before the rows comes `LOCK TABLE … IN ROW EXCLUSIVE MODE WAIT 5`, the lock that every change takes anyway.
  - A change can still wait: an insert or a new key for another session's row with the same key, a delete for a child row when the foreign key has no index, and whatever a trigger does. If it doesn't end in time, the connection is given up as in 2.21b, after 5 seconds instead of 10, and never committed (*tried*).
- **The concurrency check** compares numbers and dates by their value and texts exactly, whatever the session's sorting rules are. To `=`, 12:00 +02:00 and 10:00 +00:00 are the same moment (*tried*), so a value with a time zone is compared by its text.
- **JSON** is compared by the text it was loaded as. Oracle's JSON can hold dates, binary data and floating-point numbers, which that text shows as plain texts and numbers; such a value isn't overwritten.
- **The filter** runs in a read-only transaction with a time limit of 45 seconds. For about a second after a table was made Oracle refuses that (`ORA-01466`, *tried*), so the app tries again. A function in the filter can leave something behind in its session, such as a package's variables, so the connection isn't used again. Without a filter there is no such transaction.
- **The review script** has the same statements with literals and a `COMMIT` at its end. An `UPDATE` of JSON also has the condition that the stored JSON holds nothing its text doesn't show, because a script has no lock that looks first.
- **The app's own statements name the table with its schema:** a trigger can change the session's schema, and the next change would go to another table of that name (*tried*). The script doesn't.
- **In the script a long text is a chain of `CLOB`s,** each of up to 1,300 characters: Oracle can't join hundreds of pieces to one `CLOB` (`ORA-01489`, *tried* with 200 ordinary lines).
- **Limits:** what a trigger saves in a transaction of its own stays after a failed apply. Each change is two round trips, one for the lock.

### Copy tables and import files (2.21k)

- **Copy Table… and Copy Tables…** between Oracle servers, **Import CSV…** and **Import Excel…**, and Replace the rows (2.14b), as for the others.
- **A new table** has columns, types, defaults, identity, virtual columns and the primary key, made as in decision 17. What it doesn't get is named in the notes. A default from a sequence is kept only within the same schema.
- **Rights:** they are checked before the table is made, because a user can have the right to make a table in another schema and not the one to drop it (*tried*). With an identity column in another schema that also takes the four `ANY SEQUENCE` rights.
- **Append** is one transaction. Triggers run and are named; one that commits in a transaction of its own can leave something behind after a failed copy. The driver's `Cancel` is never used for an array of rows: the driver can close the connection then, which saves the rows that were in. An identity's next number is moved after the commit, because that is an `ALTER TABLE`; when it can't be moved, the rows stay and a note has the statement.
- **Replace the rows** uses `DELETE`, never `TRUNCATE`, which commits.
- **Text** keeps its type between servers with the same character set. Otherwise it goes into `VARCHAR2(n CHAR)`, because it can need more bytes; that holds at most 4,000 bytes whatever `n` says. A value that doesn't fit stops the copy and names the column.
- **Values** go as arrays of the driver's own types, with four exceptions (*tried*): a `BINARY_FLOAT` and a `BINARY_DOUBLE` are read as .NET's, because the driver's own lose bits; a long text or binary value is sent as a `LONG`, ten times as fast as a `CLOB`; a moment with a time zone goes as UTC and the zone's name, because the driver is an hour off in the hour that comes twice; and JSON goes in Oracle's binary form (OSON), because its text loses types. Beside each text the source's server sends its hash, which the app compares with what it was given, because the driver changes or drops bytes that are no characters without an error. On a server whose character set isn't Unicode only a `U+FFFD` in the text is noticed.
- **A server whose character set isn't Unicode** gets `NVARCHAR2` and `NCLOB` columns for new tables, so no character is lost. Into existing columns, a character it doesn't have stops the copy.
- **Import's column types:** `CLOB`, `NUMBER(10)`, `NUMBER(19)`, `NUMBER`, `NUMBER(1)` or `BOOLEAN` (23), `DATE`, `TIMESTAMP`, `TIMESTAMP WITH TIME ZONE`, `VARCHAR2(36)`.

### Copy to and from other types, and Convert to… (2.21l)

Oracle gets the two halves that [copy-across-types.md](copy-across-types.md) describes, and can then copy to and from every other SQL server type. That spec has the details, with Oracle as the source and as the target, since this step.

| Shared type | From Oracle | A new column in Oracle |
|---|---|---|
| `Boolean` | `BOOLEAN` (23) | `BOOLEAN` from 23, `NUMBER(1)` before |
| `Int16`, `Int32`, `Int64` | `NUMBER(p)` up to 4, 9 and 18 digits | `NUMBER(5)`, `NUMBER(10)`, `NUMBER(19)` |
| `Decimal(p, s)` | other `NUMBER(p, s)`; a negative scale as a whole number | `NUMBER(p, s)`; over 38 digits `NUMBER` |
| `Decimal` without limits | `NUMBER`, `FLOAT` | `NUMBER` |
| `Float32`, `Float64` | `BINARY_FLOAT`, `BINARY_DOUBLE` | the same |
| `Text(n)` | `VARCHAR2`, `NVARCHAR2`, `CHAR`, `NCHAR`, `CLOB`, `NCLOB`, `LONG` | `VARCHAR2(n CHAR)` up to 4,000, else `CLOB` |
| `Binary(n)` | `RAW`, `BLOB`, `LONG RAW` | `RAW(n)` up to 2,000, else `BLOB` |
| `Date` | – (`DATE` has a time) | `DATE`, with the time 00:00:00 |
| `Time(p)` | – | text |
| `DateTime(p)` | `DATE`, `TIMESTAMP(p)` | `TIMESTAMP(p)` |
| `Instant(p)` | both types with a time zone | `TIMESTAMP(p) WITH TIME ZONE` |
| `Uuid` | – | `VARCHAR2(36)` |
| `Json` | `JSON` (21) | `JSON` from 21; before, a `CLOB` that is checked to be JSON |
| as text | the interval types, `ROWID`, `UROWID`, `XMLTYPE`, `VECTOR` | |
| not copied | `BFILE`, object types, nested tables | |

- **The review names, before anything is written:** an empty text becomes NULL in Oracle (every text column); an eighth and ninth digit of a second is lost; a region's name becomes its offset.
- **A value stops the copy** when it is an empty text for a column without NULL, more than 4,000 bytes for a `VARCHAR2`, a number with more digits than `NUMBER` keeps, a date before year 1, or one of the ten days of October 1582 that Oracle's calendar leaves out.
- **Convert to…** takes views, procedures and functions from Oracle, and to Oracle; not packages.

**How an object is checked** (*tried* on both servers). `CREATE` can't be rolled back.

- **A view** with a mistake is refused by the server, also by `CREATE OR REPLACE VIEW`: the old view stays, with its permissions. Only its comments go when it is replaced, which the result says. Replacing is refused when the old view has triggers or constraints, which Oracle would drop.
- **A procedure or function** is created with mistakes too, and `CREATE OR REPLACE` puts it in the place of one that worked. So the app compiles it first under a name that nobody has (`MDBNAV_CHECK_` and 16 random characters), reads the mistakes, and drops it again. Only when there are none it runs the real `CREATE`, with `OR REPLACE` for an old one of the same kind, which keeps its permissions. Where a procedure becomes a function or the other way round, the old one is dropped first, and made again when the new one fails.
- **Two objects that need each other** can't work in Oracle outside of a package: a function that calls another one which calls the first, or a view with a function that reads it. Oracle accepts the second one, and then both are invalid. The check's copy doesn't show it, because what it uses still uses the old object. So the app follows what the copy uses through the catalog (`ALL_DEPENDENCIES`), and refuses it when the old one is there. A view that replaces another one is made under the check's name too, for this alone; in another user's schema that needs the right `DROP ANY VIEW`. What the user may not see isn't found.
- **A routine whose text has another name than the target** gets the target's: in its header, behind its `END`, and where it calls itself as `name(…)`. Where that name also stands alone (a table's alias, a call without brackets) or behind the schema, the app can't tell what it means, and the routine could go on calling the one that has its old name there. Such a text can only be opened as a script. The check's copy has another name too, so a routine that calls itself with its schema or without brackets is refused: with a mistake that isn't one (`PLS-00201`), or because it uses the one that is there.
- When the server holds the check's compile up, the app answers after 30 seconds and drops the copy on another connection when the server is done. When the check's copy can't be dropped, the message names it. In another user's schema the app creates routines only with the right `DROP ANY PROCEDURE`, so that it can.
- **A view that declares a SQL macro** (`WITH FUNCTION … SQL_MACRO`) isn't created: Oracle runs the macro while it creates the view, also for the check, and it can drop a table (*tried*). A routine can't declare one in its own SQL. A macro that is in the schema already runs when something that uses it is compiled.
- **What the check doesn't see:** an index on a function that is replaced keeps the values that the old function computed, and stays valid, so a query by it can give wrong rows until the index is built again (Oracle's own behaviour, *tried*). A routine that uses something with `ACCESSIBLE BY` the old routine is refused, because the check's copy has another name.
- **From Oracle:** a routine whose text is wrapped isn't converted, because only the server can read it. The prompt says that an empty text is NULL in Oracle.

### Docs and website (2.21m)

- README, `docs/api.md`, `docs/security.md`, `docs/hosting.md`, `docs/releasing.md`: whatever the steps before haven't already changed.
- The website lists Oracle as supported, with the versions it was tested on, and says that it isn't in the live demo. Beside the name it shows a red "O" ring, drawn in `DatabaseLogo.tsx` (the owner's choice, 2027-01-02; 0.5l had a tile with the letters ORA). The ring is Oracle's mark, and Oracle's rules for using it couldn't be read. The page `/databases/oracle/` came with 0.5l.
- **Not said to be tested anywhere,** because nobody tried it: Oracle 19c, and a cluster. Copies, imports and Convert to… on a server whose character set isn't Unicode have unit tests only. Nothing says how good a real AI model is at converting from and to Oracle.

## Contract changes

All are additive.

| Where | Change | Step |
|---|---|---|
| `ServerType`, the API's server type names | New `Oracle` | 2.21a |
| `ServerTypes`, `sqlDialect.ts` | New `DatabaseIsService`: the connection's database is a service name, and required (decision 8). Kept in sync across server and UI | 2.21a |
| The result of connect and reconnect | New `openDatabaseName`: the schema that was opened, for Oracle; null for every other type | 2.21a |
| `GET /api/auth/settings` | New `oracleEnabled`: whether this build has Oracle support | 2.21a |
| Connect and reconnect as a demo guest | `403` for Oracle | 2.21a |
| `ConnectionGuard` | `Public` refuses Oracle | 2.21a |
| `IQueryRunner.ServerWork` | Used by Oracle too; its comment changes | 2.21b |
| `QueryNotice.IsOutcome` | New: what became of a script's changes. Sent also after a run limit and beyond 1,000 notices | 2.21b |
| `ISchemaReader.GetPackages`, `IPackageScriptGenerator`, `IScriptGenerator.GetDropViewScript` with a token, `GET databaseSchema/packages` and the package scripts' routes | New. For the other servers the list is empty and a package script is refused with `400`, `Not available for ….`; `hasPackages`, `convertsObjects` and `slowDefinitions` in `sqlDialect.ts` | 2.21e |
| `CompletionFunction.Kind`, `CompletionFunction.Members` | New kind `package`, with what can be called in it. `members` isn't in the answer for anything else | 2.21f |
| `CompletionSchema.NamesInQuotes`, `namesInQuotes` in the answer | New: the names that need quotes. Only Oracle sends it | 2.21f |
| `IDatabaseClient.VersionNotes` | New, with a default of null: what the server's version doesn't have, for the assistant's prompt | 2.21f |
| Plan column's `dataTypeName` | New `oracle-json` | 2.21h |
| `ServerSessions.Instance`, `ServerLocks.Instance`, `instance` in the answers | New: the instance's name when the server is a cluster, else null | 2.21i |
| `TableSizes.IsEstimate`, `TableSizes.UnknownTables`, `isEstimate` and `unknownTables` in the answer | New: the sizes come from the last statistics, and how many tables have none. False and 0 for the other servers | 2.21i |
| `convertsObjects` in `sqlDialect.ts` | Gone again: Convert to… takes Oracle like the others | 2.21l |
| `emptyTextIsNull` in `sqlDialect.ts` | New: an empty text is NULL there. Kept in sync with `EmptyAsNull` in `OracleTableEdits.cs` | 2.21j |
| `TableCopyLimits.NameMaxLengthOf`, `sqlDialect.ts` | 128 for Oracle, counted in bytes by the provider | 2.21k |

`DatabaseScripts` is never declared for Oracle ([non-goals](#non-goals)).

## Testing

- **Unit tests:** a new project `tests/MDBNavigator.Providers.Oracle.Tests`, without Docker: the splitter, which scripts have a transaction of their own, the descriptor and what must not get into it, cell values, the error describer with its places, quoting and literals, the copy and import SQL, and the forbidden names of decision 13.
- **API tests on both servers.** Each `Oracle<Feature>Tests` class is written once and runs on Oracle Free 23.26 and on XE 21. Together they need more than 5 GB of memory, so they run one after the other, as a part of their own (`--filter "FullyQualifiedName~Tests.Oracle"`, because `~Oracle` also matches a MySQL test), and in CI in a job of their own.
- **Stop has a test for a locked row:** the update is stopped, the lock is released, and the row must be unchanged. The same for Apply, import and copy.
- **The redirect has a test:** a false listener redirects, and in `Public` mode the app must not even have contacted it.
- **The demo has a test:** a guest's connect and reconnect give `403`. CI checks that the demo's image has no Oracle driver and its Compose configuration no Oracle service.
- **The build switch** has a CI build without the driver.
- **The sample** is built and started in the Oracle job of CI, which compares the checksum of all rows of the big table with the one the other samples' rows have.
- **TLS check** (`tools/tls-check`): a `TCPS` port with the right name, a wrong name and an untrusted certificate. TLS there is nginx's, in front of Oracle: a listener needs its certificate in an Oracle wallet, and the images can't make one, because they have no Java. The app's side is the same.
- **Packages:** `Testcontainers.Oracle` (MIT), in the version of the others. **Docker images,** for tests, CI and the sample only, never in the app's image: Oracle Free and XE, both under Oracle's terms, not open source. That belongs to the exception of decision 3. The scripts that gvenzl's images add are Apache-2.0.

## Steps

Each step ends with a working app, green tests and its docs updated. One commit per step on `2.21-oracle`.

| Step | Contents | Needs |
|---|---|---|
| **2.21a** Connect and tree | Driver, notices, build switch; descriptor, encryption, guard; refused to guests; tree; connect dialog; test projects, both containers, CI | – |
| **2.21b** Run scripts | Splitter, transactions, streaming, cell values, limits, Stop | a |
| **2.21c** Errors, messages, editor | Error describer, compile errors, `DBMS_OUTPUT`, `oracle` editor language | b |
| **2.21d** Sample database | Sakila and `MEASUREMENTS`, the Compose profile | a |
| **2.21e** Scripts, packages | Script generator, the Packages folder | b |
| **2.21f** Autocomplete, assistant | Completion, quoting, prompts | c, e |
| | **The owner's review** | |
| **2.21g** ER diagram | Tables and foreign keys | a |
| **2.21h** Plan viewer | Explain and Analyze, the parser | c |
| **2.21i** Server activity | Sessions, locks, sizes, Cancel, End session | b |
| **2.21j** Edit data | Rows, filter, review script, apply | b |
| **2.21k** Copy tables, import files | Temporary name, array binding, several tables | e, f |
| **2.21l** Other types, Convert to… | Both halves, the review's remarks, prompts | k |
| **2.21m** Docs and website | What is left | all |

## How the steps are built

As in 2.8 ([how](sql-server.md#how-the-steps-are-built)): an Opus agent writes the plan, a second agent reviews it, a Sonnet agent writes the code, an agent runs the checks, a fresh agent reviews the code, and the step is committed on `2.21-oracle`.

**One part per session** (the owner, 2026-12-31). A step has two parts, each in a new session:

| Part | Model of the session | Ends when |
|---|---|---|
| Plan: write it, have it reviewed | Opus | the plan is in `docs/plans/`, with its Review section, not committed yet |
| Build: code, checks, code review | Sonnet; an Opus agent reviews the code | the step is committed, its plan with it |

2.21a's plan was written with the spec, so its review is the first thing its build session does, by an Opus agent.

**Every session ends with a comment to the owner**, also one that stopped early:

1. What is done and verified, and what is open.
2. "Start a new session now", with the model to choose.
3. The prompt for it, in a code block, ready to paste. It names the part and the step, the files to read first (`CLAUDE.md`, this spec, the plan), and whatever the next session must know that isn't in a file. After 2.21f and 2.21m there is no such prompt but what the owner should review.

A session never goes on to the next part by itself. The owner's script may start the next session with that prompt (the owner, 2026-12-31). It gives the closing comment a fixed form, and stops where a session has to wait for the owner.

**Keeping up with `master`:** a plan session begins with `git fetch` and a look at what `master` has that the branch hasn't. If there is something, and nothing uncommitted is in the way, it merges `master` into `2.21-oracle` (a merge, never a rebase), builds, and runs the tests of what both sides touched, before it plans. A conflict that needs a decision is the owner's: the merge is aborted, and the session asks. The other way, into `master`, only the owner merges, at the end.

A step stops and waits for the owner when a question touches this spec, a check still fails after two rounds of fixes, another server's test would have to change, or after 2.21f.

**Before 2.21a:** Docker must run on the owner's machine, with about 4 GB of memory free for one Oracle server.

## Risks

| Risk | What we do |
|---|---|
| A stopped statement goes on waiting in the server. | It is never committed, so nothing is saved; the message says that it may still wait, and it keeps its user's place until it ends (2.21b). Left: a PL/SQL block that commits by itself. |
| A redirect sends a connection past the guard's address check. | Refused in `Public` mode (decision 9). |
| The app's own certificate check and the driver's see different certificates. | The driver accepts only the owner that the app has checked, from a trusted authority (decision 11). What is left is in `docs/security.md`. |
| 19c behaves differently from the servers we test on. | Nothing newer than 19c without asking for the version (decision 6); the docs say that it isn't tested. |
| Oracle changes the driver's licence. | The version is fixed, and each update looks at the licence again. The build switch gives an app without it. |
| A view of a paid pack gets into a query. | The unit test on the names (decision 13). |
| Oracle's containers are big and slow. | One at a time, a CI job of their own, images that start with a finished database. |
| XE's image isn't updated any more (last in October 2024). | It is only a test server. If it is withdrawn, Oracle Free alone stays, and the docs say so. |
| Catalog views are slow on servers with very many objects. | One schema at a time (decision 7); each query is measured on a big one. |

## Later

- Sequences, synonyms, triggers, types and object tables (`CREATE TABLE … OF`) in the tree, the last also in the diagram, and marking objects that don't compile.
- Creating and dropping a schema.
- Wallets and client certificates, `AS SYSDBA`, connecting by SID.
- Live lines from `DBMS_OUTPUT` while a block runs.
- Sessions of all instances of a cluster.
- Converting packages.
- A test on a real 19c, if somebody offers one.

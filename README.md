# MDBNavigator

[![CI](https://github.com/KalliMan/MDBNavigator/actions/workflows/ci.yml/badge.svg)](https://github.com/KalliMan/MDBNavigator/actions/workflows/ci.yml)
[![Website](https://img.shields.io/badge/website-mdbnavigator.com-2563eb)](https://mdbnavigator.com/)
[![Live demo](https://img.shields.io/badge/live%20demo-try%20it-2ea44f)](https://demo.mdbnavigator.com/?code=82411ca43b0571c0578431eed50a03b4)

An open-source database navigator and SQL client that runs in the browser: connect to a PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle or MongoDB (or FerretDB) database server, or open SQLite files from a folder on the app's server, browse the databases, tables, views, functions and procedures, generate scripts, and run SQL, or mongosh's commands on MongoDB. A built-in AI assistant, off until you give it an AI service, writes, explains and fixes queries. Nothing to install on your machine.

**Query results stream into the grid while the query is still running**: the first rows show at once, even for a million-row result, and the run can be cancelled at any time.

**Website: [mdbnavigator.com](https://mdbnavigator.com/)**, with a video and pictures of what it does.

## Try the live demo

**[demo.mdbnavigator.com](https://demo.mdbnavigator.com/?code=82411ca43b0571c0578431eed50a03b4)** gives you a 10-minute session, already connected to read-only sample databases: Pagila on PostgreSQL, Sakila on MS SQL Server and on MariaDB, and Sakila as documents on FerretDB, each with a table (or a collection) of a million rows. **The demo's MongoDB is [FerretDB](https://github.com/FerretDB/FerretDB)**, an open-source server that understands MongoDB's commands, not MongoDB's own server; [what differs there](#ferretdb-in-the-demo). SQLite and Oracle are not part of the demo. Give your name and email, and the sign-in link comes by email.

## Run it with Docker

You need [Docker](https://docs.docker.com/get-started/get-docker/) and [Git](https://git-scm.com/downloads). Three lines build the app on your own computer and start it, with sample databases to look at:

```sh
git clone https://github.com/KalliMan/MDBNavigator.git
cd MDBNavigator
docker compose up --build
```

The first start takes a few minutes. Then open http://localhost:8080 and sign in as `admin@example.com` with the password `change-this-password`. Only this computer can reach the page.

- **Your own email and password:** copy `.env.example` to `.env` and change them there before the first start. The account is made only once, at that start.
- **Databases on the same machine** are at the host `host.docker.internal`, not `localhost`. On Linux that name needs [one more setting](#with-compose).
- **Free and open source** (Apache 2.0), for x86-64 and ARM, Macs with Apple chips included. Only Oracle's driver in it is not open source, and [can be left out](#docker).
- The sample databases, and more of them: [With Compose](#with-compose). The app alone, updates, settings and HTTPS: [Docker](#docker).

## A short tour

Two minutes, no sound, on three servers. PostgreSQL: a query typed with autocomplete, its plan, a million rows streaming in and stopped partway. MS SQL Server: a query written by the AI assistant, and a CSV file imported into a new table. MariaDB: the ER diagram, a row edited, a table copied to another database. The same video is on the website.

<!-- GitHub plays a video in a README only from a file uploaded on github.com, not from a path in the repository.
     This is website/public/start/tour.mp4; after a new take, upload it again and replace the address
     (tools/start-video/README.md, "Putting it on GitHub"). -->

https://github.com/user-attachments/assets/586f03bc-3d06-41ce-883f-fa7eb1e5f97f

## Screenshots

Taken in the live demo, on the sample database. The ER diagram, the query plan and the autocomplete are also on the website (`website/public/start`).

### A query and its result

<p align="center">
  <img width="1280" alt="The sample database's tables, a query and its result" src="website/public/start/app.png" />
</p>

### ER diagram

<p align="center">
  <img width="926" alt="The ER diagram of the sample database" src="website/public/start/diagram.png" />
</p>

### Query plan

<p align="center">
  <img width="1246" alt="An Explain Analyze plan as a tree" src="website/public/start/plan.png" />
</p>

### Autocomplete

<p align="center">
  <img width="735" alt="Autocomplete listing a table's columns" src="website/public/start/autocomplete.png" />
</p>

## Guides

On the website:

- [What works with each database](https://mdbnavigator.com/databases/)
- [Move data between databases: how it works and what is missing](https://mdbnavigator.com/copy-tables/)
- [Copy tables between databases, step by step](https://mdbnavigator.com/copy-tables-step-by-step/)
- [Copy tables from SQL Server to PostgreSQL](https://mdbnavigator.com/copy-tables-sql-server-to-postgresql/)
- [Convert a T-SQL procedure to PostgreSQL](https://mdbnavigator.com/convert-t-sql-procedure-to-postgresql/)
- [SQL Server client in the browser, for Mac and Linux](https://mdbnavigator.com/sql-server-client-browser-mac-linux/)
- [A GUI for FerretDB](https://mdbnavigator.com/ferretdb-gui/)

## Features

- **Streamed results.** Rows arrive over SignalR in batches while the query runs, into a virtualized grid that stays fast with large and wide results. Cancel at any time; a row limit per result set (100,000 by default) protects the browser.
- **Query plans.** Explain (F7) shows the plan PostgreSQL would use for the selected statement as a tree, with each step's share of the cost. Explain Analyze (Shift+F7) runs the statement inside a transaction that is rolled back, and shows real times, rows and buffers. Expensive steps, and row estimates that were off by 10× or more, are marked. On MS SQL Server both take a whole batch, with a plan for each of its statements, and also show the server's warnings and the indexes it misses. On MySQL (8.3 and later), MariaDB and Oracle, Explain Analyze takes only queries and runs them read-only. SQLite has Explain only, and its plans have no costs: the steps, with full scans, sorts and indexes that SQLite builds for the one statement marked, and a sentence on what each step does. With an AI service set up, Ask AI beside the plan says which step is expensive and what could help.
- **ER diagram.** The database's menu in the tree has Show diagram: its tables as boxes with their columns, and the foreign keys as lines from column to column (a bar at the referenced table, a crow's foot at the referencing one, dashed when the columns can be null). Laid out automatically; zoom with the wheel, pan, drag tables, click one to highlight its relations, double-click to see its rows. Up to 200 tables; positions are not saved. Save it as a PNG or SVG picture, in the app's theme.
- **Server activity.** A tab per server with its sessions and what each is running, who blocks whom, the locks, and the largest tables of a database. Cancel a running query or end a session, when the database user is allowed to. The sessions refresh every 5 seconds while the tab is on screen. On MS SQL Server there is no cancelling, only ending the session. On MySQL and MariaDB a database user without the `PROCESS` privilege sees only their own sessions, and MariaDB lists a lock only while a session waits for it. On Oracle the database user needs the role `SELECT_CATALOG_ROLE` to see sessions and locks. Not available in the public demo. See [server activity](docs/security.md#server-activity).
- **Edit table data.** Edit Data in a table's menu opens its rows (up to 1,000, filtered by a `WHERE` condition if you like) for editing: change cells, set NULL, add and delete rows, copy a value with Ctrl+C. Review changes shows the statements; Apply runs them in one transaction, and stops if someone else changed a row in the meantime. Tables with a primary key only. On MS SQL Server, MySQL, MariaDB and Oracle a value that its column would change (round, cut, store as another character) is refused, with the reason. On MySQL and MariaDB timestamps are shown in UTC here, and tables that can't roll back, such as MyISAM's, are read-only. To Oracle an empty text is NULL, and the grid shows it so. Not available in the public demo. See [editing table data](docs/security.md#editing-table-data).
- **Copy a table.** Copy Table… in a table's menu copies it, structure and rows, within its server, to the same or another database, and Copy Table to Another Server… to another connected one: as a new table (columns, types, defaults, identity and the primary key) or into an existing one, matching columns by name. Rows go server to server, with progress and Stop; nothing is written unless the whole copy succeeds. On MS SQL Server, MySQL, MariaDB, SQLite and Oracle a copy that would change a value is refused, and one that succeeds names what the new table doesn't have. MySQL and MariaDB count as one type, so a table can go from one to the other. Between SQLite files a new table also keeps its checks and unique constraints. See [copying tables](docs/security.md#copying-tables). Not available in the public demo.
- **Copy a table to another database type.** Copy Table to Another Server… also goes between PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle and SQLite files, in every direction (into a file only with `Sqlite:AllowWrites`). A review comes first: each column's type on the other server, what is lost, and which values would stop the copy. A new table gets the columns, `NOT NULL`, the primary key and automatic numbering (from Oracle for whole numbers of up to 18 digits, and for longer ones, such as an `INTEGER`, only into MS SQL Server; not for a plain `NUMBER`, nor where a trigger numbers the rows), but no defaults, indexes, foreign keys or triggers; its `CREATE TABLE` statement can be opened as a script instead. A value that the other server can't hold stops the copy, and nothing is written. In the public demo you get the review and the script, not the copy. See [copying between database types](docs/api.md#copying-between-database-types).
- **Copy several tables.** Copy Tables… in a database's menu copies up to 200 tables of a schema into new tables of another database, of the same or another type, or into existing ones, adding the rows or replacing them, in the order their foreign keys need. Replacing deletes the old rows of the picked tables before it copies, so a table whose copy then fails, or isn't reached after Stop, stays empty until you copy it again. PostgreSQL's partitions aren't offered, since their partitioned table brings all the rows, into one ordinary table. Each table is copied by itself, so one that fails doesn't undo the others, and the result lists both. Between two types one review covers all of them. Not available in the public demo.
- **Import CSV.** Import CSV… in a table's menu adds a file's rows to it; in a database's Tables menu, it makes a new table. The dialog detects the delimiter, suggests column names and types from the first 1 MB, and maps the file's columns to the table's by name. Open as script shows the `CREATE TABLE` and `INSERT` statements; Import sends the whole file (up to 100 MB), written in one transaction, with progress and Stop. In SQL Server, MySQL, MariaDB, SQLite and Oracle a value that its column wouldn't hold exactly (one that would be rounded, for example) ends the import, with its line and column. In the public demo you get the preview and the script, not the import. See [importing CSV files](docs/security.md#importing-csv-files).
- **Import Excel.** Import Excel… in the same menus takes an `.xlsx` workbook: pick one sheet or named table, and it goes through the same preview, suggested types, column mapping, Open as script and Import as a CSV file. The workbook is read in your browser and never uploaded: the server gets the chosen sheet as CSV text (up to 100 MB). Dates and times arrive as dates and times, a formula gives its last calculated value, empty rows are skipped, and cells with an Excel error such as `#N/A` are imported as empty, which the dialog says. Old `.xls` files and workbooks with a password aren't read.
- **AI assistant.** Ask AI in the query bar writes SQL from a description or explains a query (the selection, or the whole editor), and the Error tab's Suggest a fix proposes a corrected statement for a failed run. What it writes goes into the editor, where you can undo it; it never runs by itself. Ask AI beside a query plan says where most of the work is and what could help, such as an index or another way to write the query, and its SQL opens in a new tab. It uses the free AI services you configure (`Assistant:Providers`, e.g. Cloudflare Workers AI, with Groq as a fallback), sends only your text and the database's table and column names, for a plan also the plan as a short text and the indexes of its tables, never rows, and is off until a provider is set. For MongoDB it writes mongosh's commands from the collections and their fields, and says when an answer wouldn't run here. Daily allowances apply; the public demo's guests may use it. See [AI assistant](docs/security.md#ai-assistant).
- **Convert a procedure, function or view.** Convert to… in its menu has the AI assistant rewrite it for another connected database type: views between all types (FerretDB has none), procedures and functions between PostgreSQL, MS SQL Server, MySQL, MariaDB and Oracle. You review the new statement with a list of things to check, then open it as a script, or let the app create it on the target; nothing runs before that click. The definition, with its comments and values, and the table and column names of both databases go to the AI service, which the dialog says first; never rows. The answers are not certain to be right: "Created" means that the database took it, not that it does the same, so compare the results. A definition can have at most 20,000 characters, and each conversion is one request of the daily allowance. Needs an AI service (`Assistant:Providers`); not available in the public demo.
- Scripts run statement by statement, as in psql; on MS SQL Server batch by batch, split at `GO` lines, as in SSMS; on MySQL and MariaDB also split at `DELIMITER`; on Oracle a PL/SQL block ends at a line with only `/`, as in SQL\*Plus. Each result set gets its own tab; a failing statement stops the script and gets an Error tab with its number and line.
- **Messages tab.** After the result tabs: for each statement, how many rows it returned or changed and how long it took, and what the server said while it ran (PostgreSQL's `RAISE NOTICE` and warnings; SQL Server's `PRINT`, `RAISERROR` and informational messages), shown as it happens. On Oracle also what `DBMS_OUTPUT` prints, once its statement is over, and the mistakes in the procedures, functions, packages and triggers that a script creates. It opens by itself only when a run has no result and no error, such as an `UPDATE`.
- Several connections at once, each with a schema tree (databases, schemas, tables with columns and indexes, views, functions, procedures, on Oracle also packages).
- **Create, rename and drop databases.** The tree's menus on PostgreSQL, MS SQL Server, MySQL and MariaDB open a script for each, which runs only when you run it. MySQL and MariaDB can't rename a database, so their script moves the tables into a new one. Oracle has no such scripts: a database in its tree is a user's schema. Refresh reads the list of databases again.
- Script generation: select the first N rows, `CREATE`, `INSERT` and `DROP` for tables, plus definitions and `CREATE`/`DROP` scripts for views, functions, procedures and Oracle's packages, in the server's own SQL. On MS SQL Server, MySQL, MariaDB and Oracle a table's script names what it leaves out (SQL Server: triggers, permissions and more; the others: triggers; see [generated scripts](docs/api.md#generated-scripts)).
- SQL editor (Monaco) with PostgreSQL, T-SQL, MySQL, SQLite or Oracle highlighting, by the tab's server, one tab per query, and autocomplete for the connected database's own names: tables and views, the columns of the statement's tables (also after `alias.`), a schema's tables after `schema.`, and functions; on MS SQL Server also procedures after `EXEC`, and the script's own variables, temporary tables and CTEs; on MySQL and MariaDB also procedures after `CALL` and the columns in an `INSERT`'s list, in scripts with `DELIMITER` too; in SQLite files also SQLite's functions, `json_each` and its like with their columns, and `new` and `old` in a trigger; on Oracle also packages and what is in them after `rentals.`, a block's variables, and `:new.` and `:old.` in a trigger. A MongoDB tab, in its own colours, offers collections, methods, fields (also `address.city`), stages, operators and options, each where it fits. Names are quoted where the server needs it, `"like this"`, `[like this]` or `` `like this` ``.
- Result grid: select and copy cells, rows or columns, resize columns, sort and filter, view a full value with JSON formatted, see one row as a record (in a dialog or beside the grid), color the rows by a column's value, see the totals of the selected cells (sum, average, median and more, exact for large numbers), and export as CSV, JSON or Excel (`.xlsx`: numbers, dates and booleans as Excel's own types where every value of a column fits them, otherwise as text).
- **Query history.** Every run is remembered in the browser, never on the server: the last 200 per user, with where and when it ran and how it ended. The History button in the top bar searches them, shows one in full, copies it or opens it in a new tab.
- Saved connections, optionally with a remembered password, encrypted on the server and never sent back to the browser.
- **Encrypted connections you can check.** Choose how a connection to the database server is encrypted and whether its certificate is checked, in the words of the tool you know: pgAdmin's SSL mode (`prefer`, `require`, `verify-full`) for PostgreSQL, the same three for MongoDB, MySQL's own SSL modes (`PREFERRED`, `REQUIRED`, `VERIFY_IDENTITY`) for MySQL and MariaDB, and SQL Server Management Studio's Encryption (Mandatory, Strict) with "Trust server certificate" and "Host name in certificate" for MS SQL Server. Oracle's choices say what they do: Preferred, Required, and TLS with the certificate checked.
- Saved queries: save the editor's text under a name (Save in the query bar) and open it again in a new tab from "Saved queries" in the top bar, in any browser where you sign in. They are kept with the account, up to 200 per user.
- Each server has its own color, so it is clear where a query runs; a query tab can switch to another server or database.
- **Tabs you can arrange.** Drag a tab to another place, pin the ones to keep at the left, rename or duplicate a query, and close several at once from a tab's right-click menu. A pinned tab isn't closed by a slip of the hand: only by Close in its menu. The workspace comes back after a reload or a restart of the browser: the connections, the tabs with their text, their order and pins. It is kept in your browser, without passwords: a connection without a remembered password asks for it again. Results are not kept. Log out forgets it.
- Accounts with email and password, optionally Google, Microsoft and GitHub.
- When the server no longer has a connection (it restarted, or the connection sat unused), one banner offers to reconnect instead of an error for every click; a connection with a remembered password, one without a user (MongoDB), and SQLite, reconnect by themselves.
- Light and dark theme, and clear errors: PostgreSQL's `DETAIL`, `HINT` and `CONTEXT`, SQL Server's errors as SSMS shows them (with the procedure and line they come from), Oracle's with their `ORA-` number, and the place of the error marked in the editor.
- **Keyboard and screen reader basics**: the connection tree, its menus, the workspace tabs and the dialogs work with the keyboard (on a tab: Shift+F10 opens its menu, F2 renames, Ctrl+Shift+arrow moves it, Delete closes it); landmarks, a skip link and ARIA names for screen readers. An axe-core scan of the main screens runs in CI.

**Supported servers:** PostgreSQL, and MS SQL Server 2019 or later, for connecting, browsing the tree (databases, tables, views, procedures, functions, and a table's columns, indexes and constraints), scripts from the tree, autocomplete, the AI assistant, the ER diagram, the plan viewer, server activity, editing table data, copying tables, importing CSV files, and running scripts, with their errors, the error's place and the server's messages (see [how a script runs](docs/api.md#how-a-script-runs)). SQL Server has everything that PostgreSQL has here, except cancelling another session's query, which T-SQL can't do. SQL Server logins only (user name and password), by host and port. Azure SQL Database and Azure SQL Managed Instance should work but are not tested. Azure SQL Database's gateway needs to know the server name, and a login made by IP address (which is how this app connects, to the addresses the guard checked) is refused with error 40532 unless the user name is written as `user@servername`.

**MySQL 8.4 or later and MariaDB 11.4 or later** are supported for the same work: connecting, browsing the tree, scripts from its menus, autocomplete, the AI assistant, the ER diagram, the plan viewer, server activity, editing table data, copying tables, importing CSV files, and running scripts, with the server's errors marked in the script and its warnings in the Messages tab. The tests run on MySQL 8.4 and MariaDB 11.8; other versions may work but are not tested. Sign-in is with a user name and password, by host and port; MariaDB accounts that use `ed25519`, `parsec` or `gssapi` don't work. MySQL has no schemas inside a database, so the tree shows `film`, not `sakila.film`.

**MongoDB 8.0 and FerretDB 2.7** can be connected to, browsed, read and written: databases, collections with the fields found in their newest documents (on FerretDB in the first ones) and with their indexes, and views with their source and pipeline. A query tab runs mongosh's commands. Those that read, such as `db.films.find({ year: 2006 }).sort({ title: 1 })`, `aggregate`, `countDocuments` and `distinct`, show the documents in the grid with a column for each field; nested parts are JSON in their cell. Those that write (`insertMany`, `updateMany`, `deleteOne`, `findOneAndUpdate`, `createIndex`, `drop`, `$merge` and more) answer with a row that says what they did, and the tree follows. There is no transaction around a script: what a command has done stays done, also when a later one fails or you press Stop. The tree's menus find and count documents, and write the commands that make, rename or drop a collection, a view or an index, or that insert a document with the collection's fields; none of these commands runs until you run it. Commands are read as data: variables, loops and functions aren't there. The editor colours the methods, operators and types it knows, so a typing mistake shows before the command runs, and an error of the server comes with a hint where the app has one ("Did you mean $gt?"). Autocomplete knows the collections, the fields of their documents down to `studio.address.city`, and what a pipeline's stages made of them; the AI assistant writes, explains and fixes commands from the same names. The whole list is in [MongoDB support](docs/specs/mongodb.md#the-query-language). The tests run on both servers; other versions may work but are not tested. Sign-in is with a user name and password (SCRAM), or with neither where the server has no access control. The Database field is the database opened first, and also the one the user is looked up in: `admin` when it is empty. A connection goes to one server, by host and port: no `mongodb+srv` address, no search for the other members of a replica set, and no service that picks the server by its name in the TLS handshake, such as MongoDB Atlas. [FerretDB](https://github.com/FerretDB/FerretDB) is an open-source server (Apache-2.0) that speaks MongoDB's protocol and keeps its data in PostgreSQL. It has no views and no collations, it gives every user the right to write, and it works on after Stop until the command's time limit ([details](docs/api.md#mongodb-and-ferretdb)).

**Not there for MongoDB:** changing documents in the grid (Edit Data), the plan viewer (`explain` answers with a document), the diagram, the server's activity, copying a collection, and importing a file into one.

<a id="ferretdb-in-the-demo"></a>**Why the demo and the sample run FerretDB.** MongoDB's own server is under the SSPL, which is not an open-source licence, so here it is used only by the automated tests. FerretDB is open source and answers most of the same commands. What you notice of the difference: there are no views, so the Views folder is empty; a `collation` has no effect; some errors have other words; and a stopped command goes on in the server until its time limit, although your query has ended. In the demo you can only read, as on its other databases.

**Oracle Database 19c and later** is supported for the same work: schemas, tables with their columns, indexes and constraints, views, procedures, functions and packages. It runs SQL and PL/SQL: `/` ends a block, and each statement is saved unless the script has a `COMMIT` or `ROLLBACK` of its own. The Messages tab shows what `DBMS_OUTPUT` prints and the mistakes in what a script creates. The tree's menu writes scripts for all of them. Autocomplete knows the schema's names, a package's functions too, and the AI assistant writes, explains and fixes queries. The ER diagram shows a schema's tables and the foreign keys between them. Explain shows the plan of a query or a change; Explain Analyze takes only queries, runs them read-only, and needs a right that ordinary users don't have ([which](docs/api.md#oracle)). Server activity shows sessions, locks and table sizes; ordinary users see only table sizes. Edit Data changes a table's rows. Tables can be copied within a server, to another Oracle server, and to and from the other database types, and CSV and Excel files imported. Convert to… takes views, procedures and functions from and to Oracle, not packages. Tested on 23 and 21; 19c should work but isn't tested. Sign-in is by user name and password, with a service name. The live demo has no Oracle.

**Not there for Oracle:** scripts that create, rename or drop a schema; sequences, synonyms, triggers and types in the tree; connecting by SID or with a name from `tnsnames.ora`; and any other sign-in, such as a wallet, a client certificate, Kerberos or `AS SYSDBA`. Between Oracle schemas and servers a table with a column of `XMLTYPE`, `BFILE`, `ROWID`, `UROWID`, `VECTOR` or an object type can't be copied. A table that is copied from another database type keeps its column names as they are, and its own name unless you type another one; for a table made from a file the app suggests names in small letters. In Oracle, names with small letters need double quotes; a name in capitals that comes from Oracle needs them in PostgreSQL.

**Why MySQL and MariaDB share one entry.** MariaDB began in 2009 as a fork of MySQL. The two still speak the same network protocol and mostly the same SQL, so one provider serves both, and the connect dialog has one entry, MySQL / MariaDB. They are not identical: MariaDB has sequences and tables that keep their history, MySQL has indexes on expressions, and some error numbers and the query plans differ. The app recognises which one it is connected to, and the tests run against both. The public demo shows one of them, MariaDB, because it needs less memory; the [sample databases](#with-compose) have both.

**SQLite files** are supported for the same work, except server activity, as there is no server. The administrator names one folder on the server (`Sqlite:Folder`), and every file directly in it (`.db`, `.sqlite`, `.sqlite3`) is a database of the connection "SQLite". Every user of the instance sees the same ones. They are read-only unless the administrator allows changes (`Sqlite:AllowWrites`), then for every user and every file: scripts can write, Edit Data works on tables with a primary key, and Import CSV and Copy Table fill new and existing tables. A table of a file that may only be read can still be copied to another server. It is off until the folder is set; [Compose](#with-compose) comes with two sample files. Scripts run on them, with the same limits and Stop as elsewhere, and a mistake is marked in the script. The tree writes scripts for their tables and views. The ER diagram shows a file's tables and foreign keys, and Explain shows a statement's plan. Autocomplete and the AI assistant know a file's tables, views and columns. SQLite runs inside the app and not in a server of its own, so offer it to people you trust; the public demo leaves it out for that reason. See [SQLite files](docs/security.md#sqlite-files).

With open sign-up, the [connection guard](docs/security.md#connection-guardrails)'s default mode, `Public`, refuses MS SQL Server: SQL Server can send a connection on to another server (Azure SQL Database's `Redirect` connection policy, Always On read-only routing), past the guard's address check. To offer a SQL Server you trust on such an instance, use `AllowList` and list it. A listed server's redirects are followed, wherever they lead, so list only servers you trust; for Azure SQL Database, its `Proxy` connection policy keeps connections on the listed address. Without accounts, or with closed sign-up, the guard is `Off` by default, and SQL Server connects like PostgreSQL.

`Public` refuses MongoDB and FerretDB as well: a MongoDB server that somebody set up to do harm could bring the whole app down with one answer ([why](docs/security.md#connection-guardrails)). Here too `AllowList` lets in the servers you trust, and `Off` all of them.

`Public` refuses Oracle too: like SQL Server, an Oracle server can send a connection on to another address ([why](docs/security.md#connection-guardrails)). `AllowList` and `Off` allow it.

## Architecture

The backend follows Clean Architecture, organized as modules (a modular monolith): one deployable API, three modules, each about one problem, and inside a module the layers are separate projects.

```
MDBNavigator.API ──► Accounts                  sign-in, providers, email, the account page
                 ├─► Connections               connect, guard, cache, saved connections
                 ├─► Workbench ──► Connections.Contracts
                 │                             schema tree, scripts, running queries, saved queries
                 ├─► Providers.PostgreSQL ──► Providers.Abstractions
                 ├─► Providers.MySql      ──► Providers.Abstractions
                 ├─► Providers.Sqlite     ──► Providers.Abstractions
                 ├─► Providers.MongoDb    ──► Providers.Abstractions
                 ├─► Providers.Oracle     ──► Providers.Abstractions
                 └─► Providers.SqlServer  ──► Providers.Abstractions
```

Inside the Connections and Workbench modules:

| Project | Layer | Holds | References |
|---|---|---|---|
| `.Domain` | Domain | The entities (`SavedConnection`, `SavedQuery`) and their limits. An entity changes only through its own methods, which trim and check the values; a saved connection forgets its remembered password when the server or login changes. | No packages. Connections.Domain uses `Providers.Abstractions` for the server type. |
| `.Application` | Application | The use cases, one handler each, with their validators and DTOs, and the interfaces Infrastructure implements (`ISavedConnectionStore`, `IConnectionCache`, `IQueryRunQueue`, …). | Its `.Domain`, `.Contracts` and the SharedKernel. |
| `.Infrastructure` | Infrastructure | EF Core and SQLite, the connection cache, the query queue and its workers, the SignalR hub, the AI assistant's client, the module's registration. | Its `.Application`. |
| `.Contracts` | | What another module may use (Connections only: `IDatabaseConnector` and the connection errors). | `Providers.Abstractions`. |

`MDBNavigator.API` is the presentation layer: controllers, middleware, rate limits, CAPTCHA, security headers, error mapping. It wires the modules together.

- **Dependencies point inward:** Infrastructure → Application → Domain. Application names no ASP.NET Core, EF Core or SignalR, and Domain uses no packages at all. A layer can only use what its project references, so a wrong dependency doesn't compile.
- **Between modules** only a `Contracts` project is visible. The workbench opens a database through `IDatabaseConnector` and knows nothing else about connections.
- **Accounts is one project**, the one module without layers: it is almost entirely ASP.NET Core Identity wiring (sign-in, external providers, email, the Data Protection keys), so its Domain and Application projects would be nearly empty. Nothing references it: the other modules know a user only as the id in the session key.
- **A database provider** references only `Providers.Abstractions`. PostgreSQL, MS SQL Server, MySQL (with MariaDB), SQLite, MongoDB (with FerretDB) and Oracle are six projects side by side, each registered with one line in `Program.cs`; none knows the others. A provider declares which features its connections have, and the UI offers only those.
- **A use case** is a command or a query with one handler (`ICommandHandler`, `IQueryHandler`). A controller action gets its handler injected; logging and validation are decorators around every handler. There is no mediator library.

`tests/MDBNavigator.Architecture.Tests` checks every project's references and packages against these rules.

## Tech stack

- **Backend:** .NET 10, ASP.NET Core, SignalR, Npgsql, Microsoft.Data.SqlClient, MySqlConnector, Microsoft.Data.Sqlite, MongoDB.Driver, Oracle.ManagedDataAccess (not open source, see [Docker](#docker)) and Dapper, EF Core with SQLite, ASP.NET Core Identity, [Gatehouse.Accounts](https://www.nuget.org/packages/Gatehouse.Accounts) (provider sign-in and account emails), FluentValidation.
- **Frontend:** React 19, TypeScript, Vite, Tailwind CSS 4, Monaco Editor with `monaco-sql-languages`, `@tanstack/react-virtual`, `@dagrejs/dagre` (the ER diagram's layout), react-router, immer, axios, `@microsoft/signalr`, react-toastify, Vitest.

## Running locally

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js](https://nodejs.org/) 20 or later (22 LTS recommended)
- A PostgreSQL server. The quickest option is Docker:

  ```sh
  docker run --name mdbnavigator-pg -p 5432:5432 -e POSTGRES_USER=admin -e POSTGRES_PASSWORD=secret -d postgres:17
  ```

  For sample data, run [`mdb-navigator-ui/dummy-data.sql`](mdb-navigator-ui/dummy-data.sql) against a scratch database. It drops and recreates its tables (`departments`, `employees`, `customers`, `orders`, ...), so don't run it against a database you care about.
- Optionally, a SQL Server 2019 or later. With Docker (the image is free for development but not open source, and needs about 2 GB of memory):

  ```sh
  docker run --name mdbnavigator-mssql -p 1433:1433 -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=Choose-a-strong-1" -d mcr.microsoft.com/mssql/server:2022-latest
  ```

  Or the one from [With Compose](#with-compose), with sample data (Sakila and a table of a million rows): `docker compose --profile mssql up -d sample-db-mssql sample-db-mssql-load`, then connect to `127.0.0.1`, port 1433, as `sample` with the password `sample`. In development sign-up is open, and then the [connection guard](docs/security.md#connection-guardrails) refuses SQL Server. On your own machine, switch it off: `dotnet user-secrets set "ConnectionGuard:Mode" "Off" --project src/MDBNavigator.API`, and restart the API.

- Optionally, a MySQL (8.4 or later) or MariaDB (11.4 or later) server. With Docker (the images are GPL-licensed, used here only as the database server you connect to):

  ```sh
  docker run --name mdbnavigator-mysql -p 3306:3306 -e MYSQL_ROOT_PASSWORD=secret -d mysql:8.4
  ```

  Or one from [With Compose](#with-compose), with sample data (Sakila and a table of a million rows): `docker compose --profile mysql up -d sample-db-mysql`, then connect to `127.0.0.1`, port 3306, as `sample` with the password `sample`. For MariaDB: `docker compose --profile mariadb up -d sample-db-mariadb`, port 3307.

- Optionally, a MongoDB (8.0) or FerretDB (2.7) server. The one from [With Compose](#with-compose) is FerretDB, with sample data (Sakila as documents and a collection of a million): `docker compose --profile ferretdb up -d sample-db-ferretdb`, then connect to `127.0.0.1`, port 27017, server type MongoDB, as `sample` with the password `sample`. In development the connection guard refuses it until you switch the guard off, as for SQL Server above.

- Optionally, an Oracle Database (19c or later). The one from [With Compose](#with-compose) is Oracle Database Free, with sample data (Sakila and a table of a million rows), and needs about 3 GB of memory: `docker compose --profile oracle up -d sample-db-oracle`, then connect to `127.0.0.1`, port 1521, service name `FREEPDB1`, as `sakila` with the password `sample`. Starting it accepts [Oracle's licence for the free edition](https://www.oracle.com/downloads/licenses/oracle-free-license.html). In development the connection guard refuses it until you switch the guard off, as for SQL Server above.

- Optionally, SQLite files. Docker can make sample ones (Sakila and a table of a million rows) in a folder next to the checkout:

  ```sh
  docker build --target files --output ../mdbnavigator-sqlite docker/sample-db-sqlite
  ```

  Give the API that folder's full path, `dotnet user-secrets set "Sqlite:Folder" "<full path>" --project src/MDBNavigator.API`, and restart it. Then choose SQLite in the connect dialog.

### 1. Start the API

Run the `https` launch profile, either from Visual Studio or with:

```sh
dotnet run --project src/MDBNavigator.API --launch-profile https
```

The API listens on `https://localhost:3001` and `http://localhost:3002`; the UI's dev server proxies to the latter. On first start it creates its SQLite database, `src/MDBNavigator.API/data/mdbnavigator.db` (git-ignored).

Development settings (`appsettings.Development.json`) use accounts with emails written to the log instead of being sent: when you create an account, the confirmation link appears in the API's output. To skip sign-in on your own machine, set `Auth:Mode` to `None` in the API's user secrets.

### 2. Start the UI

```sh
cd mdb-navigator-ui
npm ci
npm run dev
```

Open http://localhost:3000 and create an account. The dev server forwards `/api` and `/batchCommandResult` to the API, so the browser sees a single origin, as in production. To pre-fill the connect dialog during development, copy `.env.development.local.example` to `.env.development.local` and set your server and credentials. That file is git-ignored, and its values are never included in production builds.

### Production build (single origin)

In production the API serves the UI itself, so the browser talks to one origin. This is required: the sign-in cookie is `SameSite=Lax` and the API has no CORS policy.

1. `npm run build` in `mdb-navigator-ui`. `.env.production` uses relative URLs (`/api`, `/batchCommandResult`).
2. Copy the contents of `mdb-navigator-ui/dist` into `src/MDBNavigator.API/wwwroot`.
3. Run or publish the API. It serves `index.html` for `/` and for any client-side route that isn't an API or hub endpoint.

The Docker image does these three steps for you: see [Docker](#docker).

## Docker

One image holds the whole app: the API with the built UI in it. To run the app alone, without the sample databases, build the image from the repository root and start it. Change the email and the password first:

```sh
docker build -t mdbnavigator:local .
docker run -d --name mdbnavigator --restart unless-stopped -p 127.0.0.1:8080:8080 -v mdbnavigator-data:/app/data -e Auth__SignUp=Closed -e Auth__Admin__Email=you@example.com -e Auth__Admin__Password=change-this-password mdbnavigator:local
```

Then open http://localhost:8080 and sign in with them. The command makes one admin account and closes sign-up. Leave `Auth__SignUp=Closed` out and anybody who reaches the page can create an account; the app then refuses databases on private addresses, your own machine's included (see [connection guardrails](docs/security.md#connection-guardrails)).

- **Update:** `git pull`, build the image again, `docker rm -f mdbnavigator`, then the same `docker run` command again. The data stays in the volume, and the app updates its database when it starts. Going back to an older version isn't supported, so copy the volume first if you may want to.
- **Remembering database passwords** is off until you set a key: add `-e SavedConnections__PasswordKey=<key>`, made once with `openssl rand -base64 32`, and use the same key every time.
- **Data:** the app's SQLite database is in `/app/data`. Keep it in a volume, or accounts, saved connections and saved queries are gone with the container.
- **Settings** are environment variables, with `__` between section and key (see [Configuration](#configuration)). Secrets such as `SavedConnections__PasswordKey` and `Auth__Admin__Password` belong there, never in the image.
- **HTTPS:** the container speaks plain HTTP on port 8080. Put a reverse proxy with TLS in front of it and set `ReverseProxy__TrustedNetworks__0` to the proxy's address or network. The sign-in cookie is `Secure`, so without HTTPS signing in works only on `http://localhost`.
- **Your databases:** inside the container, `localhost` is the container itself. To reach a PostgreSQL on the Docker host use `host.docker.internal` (on Linux add `--add-host=host.docker.internal:host-gateway` to the command), and with open sign-up allow it (see [connection guardrails](docs/security.md#connection-guardrails)).
- **Health:** `GET /health` answers `200 Healthy` when the app's own database is reachable, for a proxy or an uptime monitor.
- **`Auth:Mode = None` is not for containers:** it serves only requests from the same machine, and your browser is outside the container.
- The image runs as a non-root user.
- **Oracle's .NET driver isn't open source.** It may be passed on, and is in the image; `docker build --build-arg INCLUDE_ORACLE=false` leaves it out, and Oracle with it.

### With Compose

To try the app with a database to look at:

```sh
docker compose up --build
```

The first start builds the three images and loads the sample data, which takes a few minutes. Then open http://localhost:8080 and sign in as `admin@example.com` with the password `change-this-password`.

Connect to the bundled PostgreSQL:

| Field | Value |
|---|---|
| Host | `sample-db` |
| Port | `5432` |
| User | `sample` |
| Password | `sample` |
| Database | `pagila` |

- **Pagila** is PostgreSQL's usual sample: a DVD rental shop with about 20 tables, views and functions.
- **`demo.measurements`** has a million rows. `select * from demo.measurements` shows rows arriving while the query runs, the row limit, and Cancel.
- **Your own databases** on this machine are at the host `host.docker.internal`. Docker Desktop knows that name by itself. On Linux put this into a file `docker-compose.override.yml` next to `docker-compose.yml`; Compose reads it by itself. If you use other settings from this section in that file too, put them all under the same `app:`.

  ```yaml
  services:
    app:
      extra_hosts:
        - "host.docker.internal:host-gateway"
  ```

- **Settings:** copy `.env.example` to `.env` to change the admin's email and password, the port, or to set a key so saved connections can remember passwords.
- **Update:** `git pull`, then `docker compose up --build` again. The data stays.
- **Starting over:** `docker compose down -v` removes the app's data, the sample database and the volume with the SQLite files; the next `up` creates them again.
- **Read-only user:** `demo_reader` (password `demo-reader`, or `MDBNAV_DEMO_READER_PASSWORD` in `.env`) may only read the sample data, as guests of the public demo do. It is created with the sample database, so an existing setup gets it after `docker compose down -v`.

**SQLite is there too.** Choose `SQLite` as the server type; there is nothing to fill in. Its databases are two files, opened read-only:

- **`sakila.db`** is Sakila, the sample Pagila was made from, in its SQLite port ([jOOQ/sakila](https://github.com/jOOQ/sakila), BSD licence), downloaded when the image is built: 16 tables and 5 views.
- **`demo.db`** has the table `measurements`, with the same million rows as on PostgreSQL. `select * from measurements` shows rows arriving while the query runs, the row limit, and Stop.
- **No server runs for them.** The service `sample-db-sqlite` copies the files into a volume (about 90 MB) at every `up` and ends: `docker compose ps -a` shows it as `Exited (0)`.
- **Your own files instead:** set `MDBNAV_SQLITE_FOLDER` in `.env` to the folder they are in, as a full path or one that begins with `./`. Name the folder, not a file in it: with a file the app doesn't start, and `docker compose logs app` says so. It is mounted read-only. On Linux, the app's user (number 1654) must be able to read it. If the list of databases stays empty, check the path: Docker makes an empty folder where there is none. See [SQLite files](docs/security.md#sqlite-files) for what the app shows of a folder.
- **Changing SQLite files:** the samples are read-only and are copied again at every `up`. To work on files of your own, put this into `docker-compose.override.yml` next to `docker-compose.yml`:

  ```yaml
  services:
    app:
      environment:
        Sqlite__AllowWrites: "true"
      volumes:
        - ./my-databases:/app/sqlite
  ```

  This mount takes the place of the read-only one. On Linux the app's user must be able to write: `sudo chown -R 1654 my-databases`, or a group both share, see [Changing the files](docs/security.md#changing-the-files). With Docker Desktop, don't have a file open in another program of the PC meanwhile: SQLite's locks don't reach across, and the file can be damaged. `docker build --target files --output ./my-databases docker/sample-db-sqlite` puts copies of the samples there.
- **Without SQLite:** put this into a file `docker-compose.override.yml` next to `docker-compose.yml`; Compose reads it by itself.

  ```yaml
  services:
    app:
      environment:
        Sqlite__Folder: ""
  ```

**MS SQL Server as well.** The profile `mssql` adds a SQL Server 2022 with sample data. It needs about 2 GB more memory, and its image is Microsoft's: free for development and tests (the Developer edition), but not open source and not for production. Starting it accepts [its licence](https://hub.docker.com/r/microsoft/mssql-server). The image is for x86-64 only. It is not tested on Apple silicon: Docker Desktop's Rosetta emulation is known to run it, QEMU is not.

```sh
docker compose --profile mssql up --build
```

The first start loads the sample data, about a minute more; `docker compose ps` shows `sample-db-mssql` as `healthy` once it is ready. Then connect:

| Field | Value |
|---|---|
| Server type | `MS SQL Server` |
| Host | `sample-db-mssql` from the app in Compose; `127.0.0.1` from the app run outside Docker, SSMS or `sqlcmd` |
| Port | `1433` (outside Docker: `MDBNAV_MSSQL_PORT`, default 1433) |
| User | `sample` |
| Password | `sample` |
| Database | `sakila` (or empty: it is `sample`'s default) |

- **Sakila** is the sample Pagila was made from, in its SQL Server port ([jOOQ/sakila](https://github.com/jOOQ/sakila), BSD licence), downloaded when the image is built: the same DVD rental shop, 16 tables and 5 views.
- **`demo.measurements`** has the same million rows as on PostgreSQL.
- **`sample`** owns `sakila` and has no rights on the server itself. `sa` has them all (for example to see every session); its password is `MDBNAV_MSSQL_SA_PASSWORD` in `.env` (default `Sample-sa-password-1`). SQL Server takes it at the first start and keeps it, so set it before that.
- **Only SQL Server,** for the app run from an IDE: `docker compose --profile mssql up -d sample-db-mssql sample-db-mssql-load`.
- **Stopping and starting over:** commands without the profile leave SQL Server alone, so use `docker compose --profile mssql down` (and `-v` to delete the sample data with everything else).
- If it doesn't turn healthy, `docker compose logs sample-db-mssql-load` says why (after about five minutes of trying). `Login failed for user 'sa'` there means that `MDBNAV_MSSQL_SA_PASSWORD` differs from the one the sample's volume was created with. If it reports only a timeout, `docker compose logs sample-db-mssql` has the reason, for example an `MDBNAV_MSSQL_SA_PASSWORD` too weak for SQL Server's password policy.
- The connection is encrypted, but the certificate (the container's own, made by SQL Server) is not checked: that is the default of every connection in MDBNavigator. Unticking "Trust server certificate" would refuse this server. Compose's app has sign-up closed, so its [connection guard](docs/security.md#connection-guardrails) lets SQL Server in.

**MySQL and MariaDB as well.** The profile `mysql` adds a MySQL 8.4, the profile `mariadb` a MariaDB 11.8, each with sample data. They need about 400 MB and 200 MB of memory. Their images are under the GPL; they are only the database servers you connect to, never part of MDBNavigator.

```sh
docker compose --profile mysql --profile mariadb up --build
```

The first start loads the sample data, about a minute for each; don't interrupt it. `docker compose ps` shows `healthy` once a server is ready. Then connect:

| Field | MySQL | MariaDB |
|---|---|---|
| Server type | `MySQL / MariaDB` | `MySQL / MariaDB` |
| From the app in Compose: host, port | `sample-db-mysql`, `3306` | `sample-db-mariadb`, `3306` |
| From outside Docker: host, port | `127.0.0.1`, `3306` (or `MDBNAV_MYSQL_PORT`) | `127.0.0.1`, `3307` (or `MDBNAV_MARIADB_PORT`) |
| User | `sample` | `sample` |
| Password | `sample` | `sample` |
| Database | `sakila`, or empty | `sakila`, or empty |

- **Sakila** is MySQL's usual sample, the one Pagila was made from ([jOOQ/sakila](https://github.com/jOOQ/sakila), BSD licence), downloaded when the image is built: 16 tables, 7 views, 6 procedures and functions.
- **`demo.measurements`** has the same million rows as on PostgreSQL. `demo` is a database of its own here, because MySQL has no schemas inside a database.
- **`sample`** may do anything in these two databases, and nothing else on the server. `root` may do everything (for example see every session), and can sign in from this machine as well. Its password is `MDBNAV_MYSQL_ROOT_PASSWORD` or `MDBNAV_MARIADB_ROOT_PASSWORD` in `.env` (default `Sample-root-password-1`). The server takes it at the first start and keeps it, so set it before that, without quotes or backslashes (they can make the first start fail).
- **MySQL runs without its binary log here,** so `sample` may create functions and triggers. On a server with a binary log, which is MySQL's default, only an administrator may.
- **Only the database server,** for the app run from an IDE: `docker compose --profile mysql up -d sample-db-mysql`, or `--profile mariadb` and `sample-db-mariadb`.
- **Stopping:** as with SQL Server, commands without the profile leave these servers alone, so use `docker compose --profile mysql down`, or `--profile mariadb`. With `-v` it deletes the sample data, and everything else too: the app's accounts and saved connections, and the PostgreSQL sample.
- **If it doesn't turn `healthy`,** look at the end of `docker compose logs sample-db-mysql`. With `Loading Sakila...` or `Generating demo.measurements...` in the last lines it is still loading; a slow PC needs several minutes. Otherwise the first start was probably interrupted. The data is loaded only once, so the server then turns `unhealthy` after ten minutes, or restarts again and again.
- **Starting over with one sample:** this deletes only its data and loads it again (for MariaDB, write `mariadb` in place of `mysql`). It also helps after you dropped or renamed `demo.measurements`, which the health check looks for.

  ```sh
  docker compose rm -fs sample-db-mysql
  docker volume rm mdbnavigator_sample-db-mysql-data
  docker compose --profile mysql up -d sample-db-mysql
  ```
- The SSL modes `PREFERRED` and `REQUIRED` work. `VERIFY_IDENTITY` refuses these servers, because they made their certificates themselves.

**MongoDB documents as well.** The profile `ferretdb` adds FerretDB 2.7 with sample data. FerretDB (Apache-2.0) speaks MongoDB's protocol and keeps its data in a PostgreSQL of its own, so there are two more containers. Together they need about 160 MB of memory (up to 350 MB while the data is loaded) and 3 GB of disk: 2.4 GB for the images, 0.6 GB for the data.

```sh
docker compose --profile ferretdb up --build
```

The first start loads the sample data, about half a minute; don't interrupt it. `docker compose ps` shows `sample-db-ferretdb` as `healthy` once it is ready. Then connect:

| Field | Value |
|---|---|
| Server type | `MongoDB` |
| Host | `sample-db-ferretdb` from the app in Compose; `127.0.0.1` from the app run outside Docker, mongosh or MongoDB Compass |
| Port | `27017` (outside Docker: `MDBNAV_FERRETDB_PORT`, default 27017) |
| User | `sample` |
| Password | `sample` |
| Database | empty |

- **`sakila`** is the same DVD rental shop, laid out as one would for documents: `films` (1,000, each with its actors and categories inside), `customers` (599, with their address inside), `rentals` (16,044, with a reference to the film and the customer, and their payments inside) and `stores` (2, with their staff). The data is Sakila's SQLite port ([jOOQ/sakila](https://github.com/jOOQ/sakila), BSD licence), downloaded and turned into documents when the image is built. Five payments that belong to no rental are left out.
- **`demo.measurements`** has the same million rows as on PostgreSQL, as documents.
- **To try:** `db.films.find({ "actors.lastName": "MONROE" }).sort({ title: 1 })`, or the films rented most often:

  ```js
  db.rentals.aggregate([
    { $group: { _id: "$filmId", rentals: { $sum: 1 } } },
    { $sort: { rentals: -1 } }, { $limit: 10 },
    { $lookup: { from: "films", localField: "_id", foreignField: "_id", as: "film" } },
    { $project: { _id: 0, rentals: 1, title: { $first: "$film.title" } } }
  ])
  ```

- **`sample`** may do anything on this server.
- **Only the database server,** for the app run from an IDE: `docker compose --profile ferretdb up -d sample-db-ferretdb`.
- **Stopping:** commands without the profile leave the two containers alone, so use `docker compose --profile ferretdb down`. With `-v` it deletes the sample data, and everything else too: the app's accounts and saved connections, and the PostgreSQL sample.
- **If it doesn't turn `healthy`,** look at the end of `docker compose logs sample-db-ferretdb-postgres`. If the first start was interrupted, start over.
- **Starting over with this sample:** this deletes only its data and loads it again. It also helps after you dropped or renamed `demo.measurements`, which the health check looks for.

  ```sh
  docker compose rm -fs sample-db-ferretdb sample-db-ferretdb-postgres
  docker volume rm mdbnavigator_sample-db-ferretdb-data
  docker compose --profile ferretdb up -d sample-db-ferretdb
  ```
- This server has no TLS, so the SSL modes `require` and `verify-full` don't work with it; `prefer`, the default, does.

**Oracle Database as well.** The profile `oracle` adds an Oracle Database Free with sample data. It needs about 3 GB more memory and 10 GB of disk: 6.5 GB for the image (1.3 GB to download) and 3.4 GB for the data. It is free to use but not open source; starting it accepts [Oracle's licence for the free edition](https://www.oracle.com/downloads/licenses/oracle-free-license.html). It is only the database server you connect to, never part of MDBNavigator. The image ([gvenzl/oracle-free](https://hub.docker.com/r/gvenzl/oracle-free)) is for x86-64 and ARM; here it was tried on x86-64.

```sh
docker compose --profile oracle up --build
```

The first start loads the sample data, about a minute and a half; don't interrupt it. `docker compose ps` shows `sample-db-oracle` as `healthy` once it is ready. Then connect:

| Field | Value |
|---|---|
| Server type | `Oracle` |
| Host | `sample-db-oracle` from the app in Compose; `127.0.0.1` from the app run outside Docker, or SQL Developer |
| Port | `1521` (outside Docker: `MDBNAV_ORACLE_PORT`, default 1521) |
| Service name | `FREEPDB1` |
| User | `sakila` |
| Password | `sample` |

- **`SAKILA`** is the sample Pagila was made from, in its Oracle port ([jOOQ/sakila](https://github.com/jOOQ/sakila), BSD licence), downloaded when the image is built: 16 tables, 5 views and 2 packages. `select * from table(rentals.get_actors)` calls a function of one.
- **`DEMO.MEASUREMENTS`** has the same million rows as on PostgreSQL. In Oracle a schema belongs to a user, so `DEMO` is one too, but nobody can sign in as it.
- **`sakila`** owns its schema and may read and change the rows of `DEMO.MEASUREMENTS`, and nothing else on the server. `system` may do everything (for example see every session and end it, and use Explain Analyze, which `sakila` may not). Its password is `MDBNAV_ORACLE_SYSTEM_PASSWORD` in `.env` (default `Sample-system-password-1`; letters, digits, `-`, `_` and `.` only). The server takes it at the first start and keeps it, so set it before that.
- **Only the database server,** for the app run from an IDE: `docker compose --profile oracle up -d sample-db-oracle`.
- **Stopping:** commands without the profile leave Oracle alone, so use `docker compose --profile oracle down`. With `-v` it deletes the sample data, and everything else too: the app's accounts and saved connections, and the PostgreSQL sample.
- **If it doesn't turn `healthy`,** look at `docker compose logs sample-db-oracle`. With `Loading Sakila...` or `Generating DEMO.MEASUREMENTS...` near the end it is still loading; a slow PC needs several minutes. Otherwise the first start was probably interrupted, or `MDBNAV_ORACLE_SYSTEM_PASSWORD` has a character it may not have (the log then has an `ORA-` error after `Resetting SYS and SYSTEM passwords`; correct it before starting over). The data is loaded only once, so the server then turns `unhealthy` after ten minutes.
- **Starting over with this sample:** this deletes only its data and loads it again. It also helps after you dropped or renamed `DEMO.MEASUREMENTS`, which the health check looks for.

  ```sh
  docker compose rm -fs sample-db-oracle
  docker volume rm mdbnavigator_sample-db-oracle-data
  docker compose --profile oracle up -d sample-db-oracle
  ```
- The encryption choices "Preferred" and "Required" work. "TLS, certificate checked" doesn't: this server has no TLS port.

This setup is for one machine: the ports are open to `localhost` only, there is no HTTPS, and the passwords have defaults. Before opening it to anyone else, set your own passwords in `.env` (`sample`'s password on SQL Server, MySQL, MariaDB and FerretDB is not set from `.env`: change it with `ALTER LOGIN` or `ALTER USER`, for MySQL and MariaDB also in the service's `healthcheck` in `docker-compose.yml`; for FerretDB change it in both of its services in that file before the first start; Oracle's `sakila` has its own in the service's `APP_USER_PASSWORD` and `healthcheck`, also to be changed before the first start: letters, digits, `-`, `_` and `.` only) and put a reverse proxy with TLS in front (see `ReverseProxy:TrustedNetworks`).

### Public demo setup

```sh
docker compose -f docker-compose.yml -f compose.demo.yaml up -d --build
```

The same two services, locked down for strangers, plus Caddy in front for HTTPS: connections only to the sample database as `demo_reader`, which only the app may use, run limits, the database on an internal network, container and log limits. Caddy gets the certificate for `MDBNAV_DOMAIN` (e.g. `demo.example.com`) from Let's Encrypt and redirects HTTP, and the other names in `MDBNAV_REDIRECT_DOMAINS` (by default `www.` in front of it), to it, so the server's ports 80 and 443 must be open and every one of those names must point at it in DNS. What it does and why: [public demo](docs/security.md#public-demo). Running it on a server, step by step (server, DNS and mail records, updates, monitoring): [docs/hosting.md](docs/hosting.md).

Three more samples are optional, each with a read-only user too, and `COMPOSE_PROFILES` in `.env` switches them on (one of the names below, or several separated by commas: `mssql,mariadb,ferretdb`):

- `mssql`: Sakila on MS SQL Server Express. It needs about 2 GB of memory and an `MDBNAV_DEMO_MSSQL_SA_PASSWORD` in `.env`. See [docs/hosting.md](docs/hosting.md#13-ms-sql-server).
- `mariadb`: Sakila on MariaDB, with at most 512 MB of memory. See [docs/hosting.md](docs/hosting.md#14-mariadb).
- `ferretdb`: Sakila as MongoDB documents on FerretDB, with at most 768 MB of memory. See [docs/hosting.md](docs/hosting.md#15-ferretdb).

There is no Oracle sample for the demo: this setup builds the app without Oracle's driver.

Guests get in by invitation: send someone `https://<your address>/?code=<invite code>`. To let in everyone who finds the page, set `MDBNAV_DEMO_CODE_WEBSITE` as well: the address then works without a code. It opens a small start page (a picture of the app and a link to the project's website) whose "Try the demo" button leads on. Visitors give their name and email and agree to the demo terms, get a sign-in link by email, and press Start for a 10-minute session that is already connected to the sample databases. When the time is up they are signed out and the session's account is deleted. Returning visitors ask for a new link at `/demo/sign-in`. You get an email for every new visitor, naming the link they came by.

Visitors who want to write to you use the contact form at `/contact` (linked on the start page and in a guest's top bar): it sends the message to `Demo:OwnerEmail` as an email, with the visitor's address as its `Reply-To`, so your address stays hidden and "Reply" answers them. Nothing is stored. It is limited by the CAPTCHA, `Demo:ContactMessagesPerIpPerHour` and `Demo:ContactMessagesPerDay`.

Before the first start, set the `MDBNAV_DEMO_*` (an invite code each in `MDBNAV_DEMO_CODE_LINKEDIN`, `MDBNAV_DEMO_CODE_CV`, `MDBNAV_DEMO_CODE_FRIENDS` and `MDBNAV_DEMO_CODE_GITHUB`, at least one; a blank one switches that link off; `MDBNAV_DEMO_CODE_WEBSITE` is optional), `MDBNAV_DOMAIN`, `MDBNAV_EMAIL_FROM` and `MDBNAV_SMTP_*` values in `.env` (see `.env.example`); Compose refuses to start without them. To try it on your own machine, use `MDBNAV_DOMAIN=localhost`: Caddy then uses a certificate of its own, which the browser warns about once.

To try the demo while developing, put the `Demo` settings (all but `Enabled`) in the API's user secrets and start the **https-demo** launch profile: it is the `https` profile with `Demo__Enabled=true`, so the usual profile stays without the demo. In Development, emails go to the log unless `Email:Delivery` says otherwise.

## Configuration

Settings live in `src/MDBNavigator.API/appsettings.json`. Any setting can be overridden with an environment variable, using `__` between section and key, for example `QueryExecution__MaxRowsPerResultSet=50000`.

| Setting | Default | Meaning |
|---|---|---|
| `QueryExecution:BatchSize` | `500` | Rows per SignalR batch message. |
| `QueryExecution:CommandTimeoutSeconds` | `0` | Database command timeout, per statement. `0` means no timeout; long queries are stopped with the cancel endpoint. On MySQL and MariaDB the driver starts this timeout again at every read, so it doesn't limit a statement that keeps sending rows, and it also counts the time the browser takes to accept a batch; use `MaxRunSeconds` there. |
| `QueryExecution:MaxConcurrentQueries` | `8` | Background workers running streamed queries in parallel. Further runs wait in a queue. |
| `QueryExecution:MaxRowsPerResultSet` | `100000` | Rows streamed per result set. A longer result stops there and is marked `truncated`; the rest of the script still runs. `0` means unlimited. See [how a script runs](docs/api.md#how-a-script-runs). |
| `QueryExecution:MaxRunSeconds` | `0` | Longest a run may take; a longer run stops with an error. Unlike `CommandTimeoutSeconds`, SQL can't switch it off. `0` means no limit. Recommended with SQLite files that another program writes: a running query can keep it from writing. |
| `QueryExecution:MaxRowsPerRun` | `0` | Rows streamed per run, over all its result sets. A run that goes past it stops with an error, and the rest of the script is not run. `0` means unlimited. |
| `QueryExecution:MaxRowBytes` | `0` | Bytes of values read per row. A value that would take a row past it is cut: text and JSON keep their first 1,000 characters, anything else shows only its size. Values of 1 KB or less are never cut. `0` means unlimited. For MySQL and MariaDB this doesn't limit the memory a row takes. See [how a script runs](docs/api.md#how-a-script-runs). |
| `ConnectionCache:SlidingExpirationMinutes` | `480` | A connection's settings are dropped after this long without use, and the user has to reconnect. |
| `Auth:Mode` | `Accounts` | `Accounts`: sign-in required. `None`: no sign-in; only requests from the local machine are served, and saved connections belong to one local user. Connections saved in one mode don't show up in the other. |
| `Auth:SignUp` | `Open` | `Closed`: nobody can create an account; the first admin comes from `Auth:Admin`. |
| `Auth:Admin:Email`, `Auth:Admin:Password` | | The first admin, created at startup if it doesn't exist. Put them in user secrets or environment variables. |
| `ConnectionStrings:AppDb` | `Data Source=data/mdbnavigator.db` | The app's own SQLite database (accounts, saved connections, saved queries; used in both auth modes). A relative path is taken from the app's folder. Keep it on a persistent local disk; in Docker, mount the `data` folder as a volume. |
| `SavedConnections:PasswordKey` | | 32 random bytes in base64 (`openssl rand -base64 32`). When set, saved connections can remember passwords. A secret: user secrets or an environment variable. See [remembered passwords](docs/security.md#remembered-passwords). |
| `Authentication:{Google\|Microsoft\|GitHub}:ClientId`, `ClientSecret` | | Sign-in with that provider, switched on when both are set (user secrets or environment variables). The provider's app must allow the return address `https://{host}/api/auth/signin-google` (or `-microsoft`, `-github`). |
| `Email:Delivery` | `None` | `Smtp` turns on email confirmation and password reset; `Log` (Development only) writes the emails to the log instead. Also needs `Email:FrontendBaseUrl` (the app's address for links; called `Email:AppBaseUrl` before 0.6d), and for SMTP `Email:FromAddress`, `Email:Smtp:Username` and `Email:Smtp:Password`. `Email:Smtp:Host` and `Port` default to Brevo (`smtp-relay.brevo.com`, 587); set them only for another mail server. See the [spec](docs/specs/authentication.md) for what changes for existing accounts. |
| `RateLimiting:*` | | Limits on sign-in requests, connects, query runs and assistant requests, and the wait after failed connects. See [rate limits](docs/security.md#rate-limits-and-captcha). |
| `Captcha:Provider` | `None` | `Turnstile` (Cloudflare) or `Altcha` (self-hosted) asks for a CAPTCHA when creating an account and after repeated failed connects. See [CAPTCHA](docs/security.md#rate-limits-and-captcha). |
| `ConnectionGuard:Mode`, `Allow` | from `Auth` | Which database hosts users may connect to: `Public`, `AllowList` or `Off`. `Public` also refuses MS SQL Server and Oracle, which can redirect a connection past the check, and MongoDB, whose answers can't be checked before the app reads them. See [connection guardrails](docs/security.md#connection-guardrails). |
| `Sqlite:Folder` | | A folder on the server whose SQLite files the users may browse, read-only unless `Sqlite:AllowWrites` is on. Empty: SQLite isn't offered. A relative path is taken from the app's folder. **Every user of the instance sees every file in it**, so with open sign-up put nothing there that isn't public. Not the folder of the app's own database: the app doesn't start then. Nobody but the administrator should be able to write into it. In Docker, mount it: `-v ./my-databases:/app/sqlite:ro -e Sqlite__Folder=/app/sqlite`. See [SQLite files](docs/security.md#sqlite-files). |
| `Sqlite:AllowWrites` | `false` | Whether the users may change the files: with scripts, Edit Data, Import CSV and Copy Table. **Then every user can change and delete everything in every file of the folder,** so make backups, and don't combine it with open sign-up. The app's system user (number 1654 in Docker) needs the right to write the files and into the folder; mount it without `:ro`. A statement that writes is stopped when less than 500 MB, or a tenth of a small disk, are left. See [Changing the files](docs/security.md#changing-the-files). |
| `Sqlite:MaxConcurrentQueries` | `2` | How many SQLite queries run at once, for all users together. They run inside the app, so each keeps one of the server's cores busy. As many more wait and say so; one beyond that is refused. A run that waits holds a worker too, so keep twice this number below `QueryExecution:MaxConcurrentQueries`, or SQLite can hold up the queries of the other servers. |
| `Sqlite:MaxValueBytes` | `10000000` | The longest text or blob a SQLite query may make or read, stored ones included. A row shows at most this much, and a row that is sorted or grouped must fit in it as a whole. The limit of a statement is lower when it can hold many values at once: with the default settings from about 27 columns, 12 sorted or grouped ones, 3 `LIKE` or 2 `GLOB`. Lower it (1 MB or less) when strangers may run queries: some functions can't be stopped inside a call, and the longest one found took about 9 seconds with 10 MB. |
| `Sqlite:MaxMemoryBytes` | `268435456` | The memory all running SQLite queries may take together, sorts and temporary tables included; none of them writes to the disk. When they need more, the query that started last is stopped. A statement can go over it before it is stopped, at most to `MaxConcurrentQueries + 1` times this number; see [SQLite files](docs/security.md#sqlite-files) for what happens then. The rows on their way to the browser come on top. |
| `Demo:Enabled` | `false` | Invited guests try the app in short sessions, connected to a sample database. Needs `Auth:Mode = Accounts`, email, and the `Demo` settings below; the app doesn't start without them. See [public demo](docs/security.md#public-demo). |
| `Demo:InviteCodes` | | Invite links' secrets, each with a name: a list of `Name` and `Code` (at least 16 characters; empty switches that link off). Share `https://<your address>/?code=<code>`. Changing a code stops only its links. One entry can have `Public` set to `true`: its code is told to every browser, so visitors don't need an invite link. Secrets: user secrets or environment variables (`Demo__InviteCodes__0__Name`, `Demo__InviteCodes__0__Code`, ...). |
| `Demo:OwnerEmail`, `Demo:ContactEmail` | | Who gets an email for every new visitor and every block; the address in the demo terms for deletion requests. |
| `Demo:SessionMinutes` | `10` | Length of a guest session (1–120). |
| `Demo:SessionsPerVisitorPerDay`, `MaxActiveGuests`, `SessionsPerIpPerHour` | `3`, `10`, `3` | Sessions per visitor within 24 hours, guests at once, and sessions started from one IP address within an hour. |
| `Demo:LinkEmailsPerAddressPerHour`, `LinkRequestsPerIpPerHour`, `LinkValidMinutes` | `3`, `10`, `30` | Sign-in link emails per address and hour (more are silently not sent), link requests per IP address and hour, and how long a link works. |
| `Demo:ContactMessagesPerIpPerHour`, `ContactMessagesPerDay` | `3`, `30` | Messages from the contact form per IP address and hour, and in total per UTC day (counted in memory). The day's total matters most: the sign-in links go out through the same mail account, and its daily quota must not run out. |
| `Demo:ViolationsBeforeBlock`, `BlockHours` | `20`, `24` | Refused actions (permission errors, refused connections, limits reached) in one guest session before it ends and the visitor's email is blocked from the demo, and how long the block lasts (1–168 hours). See [violations and blocks](docs/security.md#public-demo). |
| `Demo:Connection:Name`, `ServerName`, `Port`, `UserName`, `Password`, `DatabaseName` | | The PostgreSQL database guests are connected to, and its name in the UI. The server connects them itself, so the password never reaches the browser. `Password` is a secret. |
| `Demo:SqlServerConnection:Name`, `ServerName`, `Port`, `UserName`, `Password`, `DatabaseName` | `Name`: `SQL Server sample database`, `Port`: `1433` | Optional: an MS SQL Server database guests are connected to as well. No `ServerName` leaves it out; with one, the others are needed too. |
| `Demo:MySqlConnection:Name`, `ServerName`, `Port`, `UserName`, `Password`, `DatabaseName` | `Name`: `MySQL sample database`, `Port`: `3306` | The same for a MySQL or MariaDB database. |
| `Demo:MongoDbConnection:Name`, `ServerName`, `Port`, `UserName`, `Password`, `DatabaseName` | `Name`: `MongoDB sample database`, `Port`: `27017` | The same for MongoDB or FerretDB. The start page calls it FerretDB, which is what the demo's Compose file runs. |
| `Demo:SampleProfiles`, `Demo:SqlServerConnection:Profile`, `Demo:MySqlConnection:Profile`, `Demo:MongoDbConnection:Profile` | | Optional: a sample with a `Profile` is offered only when `SampleProfiles`, a list separated by commas, has that name. The demo's Compose file passes its `COMPOSE_PROFILES`, so a sample is offered when it also runs. Without a `Profile` a sample is always offered. |
| `Assistant:Providers` | | The AI services behind the assistant (Write SQL, Explain, Fix, and Ask AI beside a query plan) and Convert to…, tried in order; none set means the assistant is off. Each entry is set by its position: `Name` (shown to users), `BaseUrl` (an OpenAI-compatible API, up to and including `/v1`), `Model`, `ApiKey` (a secret; user secrets or an environment variable, e.g. `Assistant__Providers__0__ApiKey`; optional for a local Ollama) and optionally `ReasoningEffort` (`low`, `medium` or `high`). Only your text and the database's table and column names are sent, for a query plan also the plan as a short text and the indexes of its tables, and for Convert to… the definition of the object with the names of both databases; never rows. See [AI assistant](docs/security.md#ai-assistant). Planned setup: `0`: `Cloudflare Workers AI`, `https://api.cloudflare.com/client/v4/accounts/<account id>/ai/v1`, `@cf/openai/gpt-oss-120b`, `ReasoningEffort` `low` (Cloudflare accepts it, and answers are shorter and quicker); `1`: `Groq`, `https://api.groq.com/openai/v1`, `openai/gpt-oss-120b`. |
| `Assistant:RequestsPerDay`, `RequestsPerUserPerDay`, `GuestRequestsPerDay` | `100`, `30`, `10` | Assistant requests per UTC day for the whole server, per user and per demo guest session (`0` means no limit). Counted in memory. |
| `Assistant:TimeoutSeconds`, `MaxSchemaChars`, `MaxAnswerTokens` | `60`, `12000`, `2000` | How long one service may take before the next is tried, how many characters of table and column names go into a request, and the answer's token limit (the model's reasoning counts in it). |
| `Assistant:ConvertTimeoutSeconds`, `ConvertMaxAnswerTokens` | `240`, `10000` | The same two limits for Convert to…, whose answer is a whole procedure: how long one service may take, and the answer's token limit. An answer that was cut off at the limit gives no script. |
| `RateLimiting:AssistantRequestsPerMinute` | `6` | Assistant requests per minute and user. |
| `ReverseProxy:TrustedNetworks` | | The proxies in front of the app, as IP addresses or ranges (`172.16.0.0/12`). Only their `X-Forwarded-For` and `X-Forwarded-Proto` are believed; with the list empty, only a proxy on the same machine. Needed when the proxy runs in another container or host: without it every visitor shares the proxy's address (and its rate limit), and HSTS is not sent. |

Environment variables read by the host:

| Variable | Meaning |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development` adds exception messages and stack traces to error responses. Any other value returns a generic message for unexpected errors. |
| `ASPNETCORE_URLS` | Addresses to listen on, for example `http://0.0.0.0:8080`. The launch profiles set these for local runs. |
| `ASPNETCORE_HTTPS_PORT` | When set, HTTP requests are redirected to HTTPS on this port, except in Development, where the UI's dev proxy uses the HTTP port. Leave it unset behind a TLS-terminating proxy. |
| `SSL_CERT_DIR` | Folders, separated by `:`, with the certificate authorities .NET trusts for all of the app's outgoing TLS. In the image it is `/etc/ssl/certs:/app/ca-certificates`: the system's public authorities, and a folder for your own. To check the certificate of a database server whose authority is private (a company's own, Amazon RDS, Supabase), put the authority's `.crt` or `.pem` file in that folder (`docker run … -v ./my-ca:/app/ca-certificates:ro …`) and restart: it is read at startup. On Windows the Windows certificate store is used. See [security](docs/security.md#encryption-to-the-database-server). |

## Security

The server opens database connections for its users, so an instance with open sign-up is protected in several ways. Details in [docs/security.md](docs/security.md).

- **Sign-in** with accounts; each user's connections and results are separate ([design](docs/specs/authentication.md)).
- **Connection guardrails:** with open sign-up, the server's own network (localhost, private ranges, cloud metadata) can't be reached. MS SQL Server and Oracle are then refused, because they can redirect a connection past that check, and MongoDB, because a hostile server could bring the app down; an allow list lets trusted ones in.
- **Encryption to the database server** is chosen per connection, in the words of pgAdmin, MySQL and SQL Server Management Studio (Oracle's choices say what they do). PostgreSQL's `verify-full`, MySQL's `VERIFY_IDENTITY`, Oracle's "TLS, certificate checked", and SQL Server's Strict or "Trust server certificate" unticked, check the server's certificate and its host name; the default encrypts without checking, as before. [Details](docs/security.md#encryption-to-the-database-server).
- **Rate limits** on connecting and running queries, per user, and an optional CAPTCHA on sign-up and after repeated failed connects.
- **Run limits** for public instances: time and rows per run, and a size limit per row, so one query can't hold a worker or fill the server's memory. The [public demo setup](docs/security.md#public-demo) uses them with a read-only database user.
- **Demo guests** come in by invitation (or, if you allow it, without one) and an emailed link, for 10-minute sessions in throwaway accounts, with limits per visitor, per address and in total.
- **Passwords** of saved connections are remembered only when a key is configured, encrypted with AES-GCM and never sent back to the browser.
- **Security headers,** including a Content Security Policy.

## API

All endpoints are under `/api` and need sign-in plus an `id` header with the browser tab's id. Query results don't come in the HTTP response: they are pushed over the SignalR hub `/batchCommandResult` in batches, followed by one `CommandFinished` message. The endpoints, the error format and the streaming contract are in [docs/api.md](docs/api.md).

## Development

- Backend: `dotnet build MDBNavigator.slnx`. A Release build (`-c Release`) treats warnings as errors. Package versions are set in `Directory.Packages.props` only.
- Tests: `dotnet test MDBNavigator.slnx` runs the backend's tests (xUnit): unit tests of the PostgreSQL, SQL Server, MySQL, SQLite, MongoDB and Oracle providers, unit tests of the value forms they share, unit tests of the domain entities, API smoke tests against PostgreSQL, SQL Server, MySQL, MariaDB, MongoDB, FerretDB and Oracle (23 and 21) in throwaway containers (they need Docker running; SQL Server's needs about 2 GB of memory and up to a minute to start, MySQL and MariaDB's about 500 MB together, MongoDB and FerretDB's about 1 GB, Oracle's about 2.6 GB, one server at a time; MongoDB's image is under the SSPL, not an open-source licence, and is used for these tests only) and against a temporary folder of SQLite files (no container), and the architecture tests. `npm test` in `mdb-navigator-ui` runs the UI's unit tests (Vitest).
- UI: `npm run check` (type check plus type-aware ESLint with zero warnings allowed) and `npm run build` in `mdb-navigator-ui`.
- TLS: `tools/tls-check` connects the image to PostgreSQL, SQL Server, MySQL, MariaDB, MongoDB and Oracle servers with real certificates (needs Docker); see [its README](tools/tls-check/README.md).
- Image: `tools/image-check` starts an app image as [Docker](#docker) says, and signs in (needs Docker); see [its README](tools/image-check/README.md).
- Licences: `tools/third-party-notices` writes `THIRD-PARTY-NOTICES.txt`, needed again after a package was added, removed or replaced; see [its README](tools/third-party-notices/README.md).
- Accessibility: `tools/a11y-scan` scans the main screens with axe-core and checks the keyboard paths; see [its README](tools/a11y-scan/README.md).
- CI (GitHub Actions, `.github/workflows/ci.yml`) runs all of the above on every push and pull request, and builds and starts the Docker images, the app's on ARM too.
- Releases: a version tag publishes the app's image; see [docs/releasing.md](docs/releasing.md).
- How this project is built with AI (Claude Code, one model planning and another building, and the checks every step passes): [docs/how-it-was-built.md](docs/how-it-was-built.md). The rules the AI works by are in [CLAUDE.md](CLAUDE.md), and the plans in [docs/plans](docs/plans).

## Repository layout

| Path | What it is |
|---|---|
| `src/Shared/MDBNavigator.SharedKernel` | Handler interfaces with their logging and validation decorators, the common errors, the session key. |
| `src/Providers/MDBNavigator.Providers.Abstractions` | What a database provider must offer, and the types that cross between the app and a provider. No dependencies. |
| `src/Providers/MDBNavigator.Providers.PostgreSQL` | PostgreSQL provider (Npgsql + Dapper): schema queries, script generation, streaming, cell values, error descriptions. In folders: `Provider` (registration, the client, server activity), `Schema`, `Queries`, `TableData` and `TableTransfer` (import and copy), with the rows of some catalog queries in `Models`. |
| `src/Providers/MDBNavigator.Providers.MySql` | MySQL and MariaDB provider (MySqlConnector + Dapper): connecting, the tree, script generation, running scripts, errors and warnings, autocomplete's names, the ER diagram, plans, server activity, editing table data, copying tables and importing CSV files. In folders: `Provider` (registration, the client, server activity), `Schema`, `Queries`, `TableData` and `TableTransfer` (import and copy). |
| `src/Providers/MDBNavigator.Providers.Sqlite` | SQLite provider (Microsoft.Data.Sqlite + Dapper): the folder's files, opening one with its locks, the tree, running scripts, the tree's scripts, the ER diagram, plans, autocomplete's names, editing rows, copying tables and importing CSV files. In folders: `Provider` (registration, the client), `Files` (opening a file, limits, Stop), `Schema`, `Queries`, `TableData` and `TableTransfer` (import and copy). |
| `src/Providers/MDBNavigator.Providers.SqlServer` | MS SQL Server provider (Microsoft.Data.SqlClient + Dapper): connecting, the tree, autocomplete's names, the ER diagram, script generation, running scripts, their plans, their errors and messages, server activity, editing table data, copying tables and importing CSV files. In folders: `Provider` (registration, the client, server activity), `Schema`, `Queries`, `TableData` and `TableTransfer` (import and copy). |
| `src/Providers/MDBNavigator.Providers.MongoDb` | MongoDB and FerretDB provider (MongoDB.Driver): connecting, the tree with sampled fields, indexes and views, autocomplete's names, the language's rules for the assistant, and commands that read and write. In folders: `Provider` (registration, the shared clients, the first look at a server, cursors, errors and their hints), `Schema` (the tree and its scripts), `Shell` (reads mongosh's commands as data, never as JavaScript, and writes names and values as mongosh does), `Queries` (runs them; documents as rows, values, time limits), and `TableData` and `TableTransfer`, which only say that they aren't available. |
| `src/Providers/MDBNavigator.Providers.Oracle` | Oracle provider (Oracle.ManagedDataAccess + Dapper): connecting, with the app's own check of the certificate, the tree, its scripts, the names for autocomplete and the ER diagram (`Schema`), and running scripts with their errors and messages, and query plans (`Queries`). In folders: `Provider` (registration, the client, server activity), `Schema`, `Queries`, `TableData` (Edit Data), `TableTransfer` (copying a table, importing a file, the two halves of a copy between database types), and `ObjectConversion` (Convert to…). |
| `src/Modules/Accounts/MDBNavigator.Accounts` | Accounts in the app's SQLite database: ASP.NET Core Identity, external sign-in and email sending (the `Gatehouse.Accounts` package), the email texts, the account page. |
| `src/Modules/Connections/MDBNavigator.Connections.*` | Connect and disconnect, the connection guard and cache, saved connections and remembered passwords (`Contracts`, `Domain`, `Application`, `Infrastructure`). |
| `src/Modules/Workbench/MDBNavigator.Workbench.*` | The schema tree, script generation, running and cancelling queries, saved queries (`saved_queries` in the app's SQLite database), the SignalR hub (`Domain`, `Application`, `Infrastructure`). |
| `src/MDBNavigator.API` | ASP.NET Core host: controllers, middleware, rate limits, CAPTCHA, security headers. Wires the modules together and serves the built UI in production. |
| `tests/` | Provider and domain unit tests, API smoke tests, architecture tests (xUnit). |
| `mdb-navigator-ui` | React + TypeScript + Vite single-page app. See [its README](mdb-navigator-ui/README.md). |
| `website` | The static pages of [mdbnavigator.com](https://mdbnavigator.com/), on GitHub Pages. See [its README](website/README.md). |
| `docs/` | [API](docs/api.md), [security](docs/security.md), [specs](docs/specs), [roadmap](docs/ROADMAP.md) and implementation plans. |
| `Dockerfile`, `docker-compose.yml`, `docker/sample-db`, `docker/sample-db-mssql`, `docker/sample-db-mysql`, `docker/sample-db-ferretdb`, `docker/sample-db-oracle`, `docker/sample-db-sqlite` | The app as one image, and a local try-out with sample data (PostgreSQL and SQLite files, and in profiles of their own MS SQL Server, MySQL, MariaDB, FerretDB and Oracle). |
| `tools/start-video` | Scripts that record the website's video and its four short movies. See [its README](tools/start-video/README.md). |
| `tools/a11y-scan` | The accessibility scan (axe-core) and keyboard checks. See [its README](tools/a11y-scan/README.md). |
| `tools/tls-check` | Checks the encryption options with real certificates and the app image. See [its README](tools/tls-check/README.md). |
| `tools/image-check` | Starts an app image as people do, and signs in. See [its README](tools/image-check/README.md). |
| `tools/third-party-notices` | Writes `THIRD-PARTY-NOTICES.txt`, the licences of the packages in the image. See [its README](tools/third-party-notices/README.md). |
| `Directory.Build.props`, `Directory.Packages.props`, `global.json` | Shared build settings, NuGet package versions, the .NET SDK version. |

## Contributing

Contributions are welcome. Please read [CONTRIBUTING.md](CONTRIBUTING.md). Contributors need to sign the [Contributor License Agreement](CLA.md) before a pull request can be merged.

## License

Licensed under the [Apache License 2.0](LICENSE). Copyright 2025-2026 Kalin Penchev.

The packages inside the app and their licences: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

# SQLite support

What MDBNavigator does with SQLite files, and how the work is cut into steps. This covers roadmap step **2.13** (2.13a–2.13l). Each step gets its own plan in `docs/plans/2.13x-*.md`, written just before it is built; this spec is what every plan must agree with. A plan that needs to change something here says so in its Decisions section, and the spec is changed in the same step.

Status: written 2026-12-23. Decisions 1–8 are the owner's, of the same day. The rest is the planner's proposal, which the owner reviews with this spec; a change goes into the steps that follow. 2.13a ([plan](../plans/2.13a-connect-tree.md)), 2.13b ([plan](../plans/2.13b-run-scripts.md)), 2.13c ([plan](../plans/2.13c-errors-messages-editor.md)), 2.13d ([plan](../plans/2.13d-sample-database.md)), 2.13e ([plan](../plans/2.13e-scripts.md)), 2.13f ([plan](../plans/2.13f-autocomplete-assistant.md)), 2.13g ([plan](../plans/2.13g-er-diagram.md)), 2.13h ([plan](../plans/2.13h-plan-viewer.md)), 2.13i ([plan](../plans/2.13i-writing-edit-data.md)), 2.13j ([plan](../plans/2.13j-import-csv.md)), 2.13k ([plan](../plans/2.13k-copy.md)) and 2.13l ([plan](../plans/2.13l-demo-and-docs.md)) are built, which is all of it; what they found is in this spec.

**How sure the facts are.** The ones marked *tried* were run on 2026-12-23 with the driver and the SQLite the app already has (Microsoft.Data.Sqlite 10.0.16, SQLite 3.54.0, on Windows); [the list](#facts-tried) is at the end. The others come from SQLite's documentation. A point marked **(check)** is one the documents don't settle; the plan of its step tries it before it decides, and corrects this spec if needed.

- [Goals](#goals) and [non-goals](#non-goals)
- [Decisions](#decisions)
- [Behaviour by feature](#behaviour-by-feature)
- [Contract changes](#contract-changes)
- [Testing](#testing)
- [Steps](#steps)
- [How the steps are built](#how-the-steps-are-built)
- [Risks](#risks)
- [Later](#later)
- [Facts tried](#facts-tried)

## Goals

- **Everything MDBNavigator does for PostgreSQL also works for a SQLite file,** where SQLite has it: browse, scripts, runs with limits and Stop, errors, autocomplete, the assistant, the ER diagram, the plan, edit data, copy a table, import CSV.
- **A query stays inside its file.** No statement reaches another file on the server, to read or to write.
- **A query can't take the app down with it:** Stop and the limits work although the query runs inside the app's own process.
- **An instance without a folder for SQLite is exactly as it is today.** PostgreSQL, SQL Server and MySQL behaviour does not change; their tests pass unchanged after every step.

## Non-goals

- Files anywhere but directly in the one folder: no typed paths, no sub-folders, no second folder.
- Uploading, downloading, creating, renaming and deleting files from the app. Upload and download are a later roadmap step.
- Encrypted files (SQLCipher and the like).
- Loading extensions, and functions of the user's own.
- `ATTACH`, and `VACUUM` in any form: the lock that keeps a query in its file refuses them all (decision 12).
- Rights per user or per file: whoever may sign in may use every file in the folder.
- Server activity: there is no server and there are no sessions.
- Triggers and indexes as entries of the tree. A table's indexes are in its definition, and a trigger's script can be run as any other.

## Decisions

### The owner's

All of 2026-12-23.

1. **Files come from a folder on the server first; upload comes later.** The administrator names one folder, and users choose among the files in it. Uploading a file and working on a private copy is a later step of its own. Left out for good: a path typed by the user, which reaches any file the app can read, the app's own database included; and SQLite inside the browser, which would be a second implementation of everything the providers do.
2. **The folder is the server, and each file is a database in it.** The connect dialog has nothing to fill in, the tree shows the files where another server shows its databases, and the query bar's database menu switches between them.
3. **Everything PostgreSQL has, where SQLite has it.** What writes (Edit Data, Import CSV, copying into a file) is offered only where the administrator allows writing.
4. **The folder:**
   - off until it is set: without one, SQLite isn't offered at all;
   - read-only unless a second setting allows writing, for the whole folder;
   - only the files directly in it;
   - no creating of new files;
   - every user of the instance sees the same files.
5. **SQLite joins the copy between database types (2.11) in this step,** as 2.13k. A SQLite file then copies to and from PostgreSQL, SQL Server and MySQL, and to another SQLite file.
6. **Whether demo guests get SQLite is decided at the last step,** 2.13l, after the limits have been measured. Decided on 2026-12-24: they don't get it for now ([why](#public-demo-213l)).
7. **Built by agents, committed on a branch.** Each finished step is committed on `2.13-sqlite`, one commit per step, never on `master` and never pushed. The owner reviews and merges. The steps run one after another without a question in between, except where [How the steps are built](#how-the-steps-are-built) says a step stops.
8. **After 2.11 is merged, and before MongoDB (2.15).**

### The planner's

9. **Driver: Microsoft.Data.Sqlite (MIT),** in the version of the EF Core package the app already has (two lines in `Directory.Packages.props`, kept alike), which brings SQLite itself (public domain) and SQLitePCLRaw (Apache-2.0) for the calls the driver doesn't offer: interrupt, limits, the authorizer, the progress handler (all there, *tried*). No new licence exception.
   - **The app's own database uses the same SQLite library in the same process.** So the provider changes only settings of its own connections, never one that applies to the whole process, with one exception: SQLite's memory limit (decision 15), set only while a SQLite query runs, and never without a folder.

10. **One `ServerType`, `SQLite`,** with the API name `SQLite`. A new project `MDBNavigator.Providers.Sqlite`, referencing only `Providers.Abstractions`, as the others do. Its files are sorted into folders, but share the one namespace `MDBNavigator.Providers.Sqlite`. The plans name them without their folder.

11. **A connection without a network.**
    - A connect request for SQLite sends host, user and password empty and the port 0. The guard isn't asked: the server type says that it uses no network (`ServerTypes.UsesNetwork`), because the validators and the saved connection need to know it too, and the folder setting is the permission. This holds in every mode of `ConnectionGuard`.
    - The connection is named "SQLite". It has no user and no encryption choice.
    - It isn't saved: there is nothing to remember, and a saved connection requires a host and a user. The connect dialog offers it whenever the instance has a folder, and not to demo guests. After a restart it reconnects by itself, as a connection with a remembered password does.
    - Connecting succeeds when the folder exists and can be listed, also when it is empty.

12. **The folder is the guard, and SQLite's own locks keep a query in its file.**
    - **A name from the browser is never used as a path.** The provider lists the folder and takes the entry with exactly that name, so `..\other.db` finds nothing.
    - **A file counts** when its name ends in `.db`, `.sqlite` or `.sqlite3`, it isn't empty, and SQLite doesn't refuse its first page as "not a database". SQLite itself looks, never `File` or `FileStream`: on Linux, closing a file that SQLite has open too drops SQLite's locks on it (*tried*). No link is followed, wherever it leads.
    - **The app's own database is refused:** if it lies in the folder, the app doesn't start, and says why. At startup it is found with a probe file made next to it, not by comparing paths (*tried* with links, a network path and a second Docker mount). And every file is checked when it is opened: one that has both `data_protection_keys` and `saved_connections` is answered as a name that isn't there and is left out of the list, which covers hard links, copies and a mounted single file (*tried*). One exception: the list doesn't look into a `-wal`, so a copy whose tables are still only there can appear in it by name; it isn't opened (*tried*).
    - A read-only connection is not enough: on one, `ATTACH` read another file anywhere on the disk, and `VACUUM INTO` wrote a new file (*tried*). So every connection the provider opens gets:

      | Lock | What it stops |
      |---|---|
      | The limit of attached databases is 0 | `ATTACH`, `VACUUM INTO` and plain `VACUUM`: "not authorized" or "authorization denied", since the authorizer answers first (*tried*). |
      | An authorizer, which SQLite asks before each action of a statement | Attaching and detaching, a second time (*tried*). Every `PRAGMA` that is not on a list of harmless ones. The list is in `SqliteFileConnection`. Left out on purpose: `temp_store_directory` and the like, which act on the whole process and even under `EXPLAIN`, and `database_list`, which tells the file's path (*tried*). `CREATE VIRTUAL TABLE`, whose functions can't be stopped, also where writing is allowed. |
      | Defensive mode | Changing the file's inner tables by hand (`PRAGMA writable_schema`, *tried*). |
      | The driver's default | Loading extensions: "not authorized" (*tried*). |

      All of them are set in one place, each time a connection opens; no step opens a file in another way.

    - The functions that read and write files (`readfile`, `writefile`) are not in this build of SQLite (*tried*).
    - The SQL is not scanned for keywords, here as elsewhere in the app.

13. **How a file is opened.** Read-only (`Mode=ReadOnly`) unless writing is allowed, then `ReadWrite`, never the mode that creates a file. No pool, so the app holds no file open between requests and the administrator can replace one. Foreign keys are checked, set explicitly: this build's default is on (*tried*), the `sqlite3` program's is off, and a later build must not change it under us. A locked file is waited for 5 seconds. Read-only opening still makes SQLite write a `-wal` and a `-shm` file next to a file in WAL mode, and a program of another system user could then not write any more (*tried*). So a file in WAL mode that nobody has open is read with `immutable=1`, which makes none. One small gap: if the file's program closes it between the app's look for a `-wal` and the opening, SQLite makes the two files again. A folder mounted read-only avoids it. **To write** (2.13i): never creating a file and never `immutable`. SQLite opens a file that the app's user may not write as read-only without an error, and reading it like that leaves `-wal` and `-shm` files that lock its owner out (*tried*), so the app asks first and then opens it as for reading. A file left in the middle of a change is put in order by a short writable opening.

14. **Everything that runs a user's SQL, or reads a table's rows, runs on a thread of its own and is ended by an interrupt.**
    - The driver's calls block, and neither its `Cancel()` nor a cancellation token did anything (*tried*). SQLite's `sqlite3_interrupt`, called from another thread, ended an endless query within 20 ms, and the connection was usable afterwards (*tried*).
    - Stop, `MaxRunSeconds` and the run's row limit end a run with a flag and an interrupt. SQLite forgets an interrupt that arrives between two statements, so a progress handler, which SQLite calls every 100 steps, looks at the flag too (*tried*). It also watches the memory and the statement's time.
    - **Neither reaches into a single call of a function,** nor into the work for one row, nor into a statement's preparation. `trim(x, y)` with 100 KB took 21 seconds (*tried*), so the app has its own `instr`, `replace`, `trim`, `ltrim`, `rtrim` and `unhex` that can be stopped, and slow functions get shorter values. The longest single step left took about 9 seconds: several `LIKE` or `GLOB` in one row, each counted as 10 or 25 values. After 10 seconds the run is given up, as for MySQL, and says so. The thread keeps its place until the call is over.
    - Not only runs: the filter of Edit Data, a plan, a copy and an import go the same way.
    - Reading the catalog, for the tree, the scripts, the diagram and the tables of autocomplete, is exempt: it runs the app's own SQL, never looks into a view and reads no rows. The columns of views and virtual tables are not: SQLite compiles a view to name them, so they are read on a `SqliteWork`, for autocomplete only when a place is free at once and for at most 2 seconds (`SqliteViewColumns`), after a first filter by the views' texts (`SqliteViewSizes`); for the definition and the insert script of a virtual table within 5 seconds, the wait for a place included (`SqliteWorkReads`). The rest stays on the request's thread and ends after 5 seconds, or when the request is abandoned (`SqliteReads`). With 10,000 tables the tree took under 0.2 seconds, a script 0.3 at most and the diagram 0.3; the slowest diagram of a file made to be slow that still came took 4.8 (*tried*). Opening the file isn't part of the 5 seconds. It runs nothing of the file: the statistics of `ANALYZE`, which SQLite reads then, are used only from the table that `ANALYZE` makes, not from one with computed columns or an index (`SqliteStatistics`; one function there took 6 seconds at every opening, *tried*). Files with statistics have their texts read twice; with 10,000 tables an opening took 0.15 seconds. Only when another program changes the file's tables while a connection is open does SQLite read them again without that check.
    - A file read with `immutable=1` can change during a long query without SQLite noticing. The run compares the file's length and last write before and after, and fails with a message when they differ (*tried*).
    - **After Stop nothing more is saved, and what was saved is told** (2.13i, *tried*): a commit hook refuses the commit of a run that is ending. A statement that SQLite had saved before is reported as finished, with its last rows. SQLite asks for Stop and the limits only within a statement and never in a short one, so whoever runs several asks before each (`SqliteWork.ThrowIfMustStop`); when nobody can say whether it was saved, because the disk fails or doesn't answer, the run says that.

15. **Limits of its own, because the query runs in the app's process.**

    | What | Limit |
    |---|---|
    | CPU | `Sqlite:MaxConcurrentQueries` (2): how many SQLite runs work at once, below `QueryExecution:MaxConcurrentQueries`. As many more wait and say so, and one beyond that is refused, because a waiting run holds a worker of all server types. With two endless queries on one core, the app's other answers kept their median time (*tried*). |
    | One value | `Sqlite:MaxValueBytes` (10,000,000), set as SQLite's length limit, also for stored values. For a statement that can hold very many values at once it is lower: 2,000 columns of 9 MB took 18 GB in one row before anything could stop them (*tried*). `EXPLAIN` tells how many there can be. A row that is sorted or grouped counts as one value. It is lower in a statement that can hold many values at once: with the default settings from 27 columns, from 12 columns that are sorted or grouped (a whole row counts as one value then), and from 3 `LIKE` or 2 `GLOB`. |
    | Sorting, grouping, temporary tables | Never on the disk: with SQLite's temporary files one query wrote 5.6 GB in 24 seconds, another 13.8 GB in under 100 (*tried*). `temp_store = MEMORY` on every connection, and `Sqlite:MaxMemoryBytes` (256 MB) for all SQLite queries together. It is read from SQLite's own count. The query that started last is stopped. |
    | The size of a statement | About 1.4 million steps (`SQLITE_LIMIT_VDBE_OP` 2,000,000 on every connection; SQLite doubles its room and stops at the last size below). SQLite's own limit is 250 million: 24 generated columns, each computed from the one before twice, took 1.4 GB (*tried*). An `INSERT` of 100,000 rows with 10 values has 1.1 million, twenty joined views of 90 columns 9,000 (*tried*). SQLite calls it "out of memory"; the app says that the statement is too large. |
    | A definition | 10 MB for the text of one table, view or trigger, while a file is opened and its tables are read (`SQLITE_LIMIT_LENGTH`). SQLite reads each whole: one of 200 MB took 190 MB for each request, the diagram 950 (*tried*). Since 2.13i the limit for one definition is 1 MB (below); this one ends the reading of a longer one early. |
    | Preparing a statement | SQLite's own memory limit, `(MaxConcurrentQueries + 1) × MaxMemoryBytes`, while a SQLite query runs. 26 nested subqueries need any amount of memory before anything is asked, and no setting of a connection stops them (*tried*). It also applies to the app's own database: during such a statement its calls can fail with "out of memory", 266 of 3,140 in a trial; nothing was half-written, and it recovered by itself (*tried*). |
    | A `LIKE` or `GLOB` pattern | 250 bytes: a long one on a long text can't be interrupted (*tried*). |
    | A connection's cache | SQLite's default, 2 MB. |
    | The disk | A statement that writes is stopped when less than 500 MB, or a tenth of a smaller disk, are free; the `-wal` file counts twice (2.13i). SQLite's own undo of a statement stays in memory (*tried*). |
    | A file's definitions | SQLite reads them all at each opening, and the statistics of `ANALYZE`, which only `ANALYZE` may write. More than 64 MB, 5 seconds or 1 MB for one: the file is listed but doesn't open. A script can leave 32 MB, 4 MB together and 500 KB for one (2.13i, *tried*). |

16. **Not a separate process.** It would isolate CPU, memory and crashes, but every part of the provider would need a protocol to it, streamed results included: several steps of work for a risk that is small while the files are the administrator's. The provider sits behind the same interfaces as the others, so it can move into a worker process later without changing the rest ([Later](#later)).

17. **Scripts are cut by SQLite's own rule** for where a statement ends (that of `sqlite3_complete`, written again so that a long statement is read once), so a trigger's body with its semicolons stays whole (*tried*). Each statement commits on its own unless the script opens a transaction; one still open at the end is rolled back, as for the other types, so a forgotten `BEGIN` can't lock a file for everyone.
    - **The driver never gets more than one statement of a user's text.** When its reader is closed, and in `ExecuteNonQuery` and `ExecuteScalar`, it runs all that is left of the text and loses the errors; after an interrupt too (*tried*). So the runner uses the library's own calls, one statement each, and fails if SQLite finds an end the splitter didn't.
    - **For every later step** (2.13i, 2.13j, 2.13k above all): no `ExecuteNonQuery`, `ExecuteScalar` or Dapper `Execute` with more than one statement, and SQL that a user wrote or can influence runs on a `SqliteWork`. That includes a question about a view's columns, `pragma_table_info` too: SQLite compiles the view for it (2.13f).
    - **What `sqlite3_finalize` answers counts:** a statement that isn't read to its end commits only there, and a broken deferred foreign key is told only there (*tried*).

18. **A value has a type, a column only suggests one.** SQLite stores any value in any column: in one column declared `date`, one row held a text and the next a number (*tried*).
    - A result column carries its declared type (empty for an expression). Its category is that of its values in the first batch; mixed or without a value, SQLite's own rule for the declared type decides. The declared type alone would be wrong: `count(*)` has none, and a column declared `date` counts as numeric (*tried*). Each cell is shown as what it is: a number, a text, a blob, or NULL. No new cell forms were needed.
    - Dates and booleans are not types in SQLite: they are texts or numbers, and shown as stored.

19. **Writing follows SQLite's own rules too.**
    - The app reads a typed value by the column's declared type, refuses what SQLite would change without a word, and binds the value with its type (2.13i). Bound as text, as first planned, a `7` typed into a column without a type would become a text.
    - `CREATE TABLE` can be rolled back in SQLite, so "nothing is written unless everything is" is one transaction, for a new table too. It takes the file's write lock at its start.
    - **One writer per file.** A second writer waits a few seconds and then gets "database is locked" (*tried*), with a hint that somebody else is writing. Readers go on reading (*tried*, in the default journal mode) until the transaction outgrows SQLite's cache, about 2 MB: from then on nobody else can begin to read the file until it ends (*tried*).
    - **A transaction waits for others 10 seconds at most** (2.13i, *tried*): 5 for all its statements together, and 5 for its `COMMIT`. (An import repeats its commit for about 30 seconds, 2.13j.) A statement outside a transaction has 5 for all that SQLite does inside it. The wait is the app's own (`SqliteLockWait`), and Stop ends it. Only while a file is being opened that is locked against reading, the driver waits, up to 5 seconds, and Stop takes effect after that. SQLite's own (`busy_timeout`) begins anew at each call, and beside a reader each one that outgrows SQLite's cache waits: 1,000 inserts of 100 KB would have taken 90 minutes, and one insert of 60,000 rows into a full-text table was still running after 40 seconds. When the wait is used up a call fails at once, and SQLite keeps the changes in memory. A transaction that has read before it writes gets "database is locked" without a wait: SQLite's own rule.
    - The app never changes how a file keeps its journal.

20. **Which features a connection has depends on the setting.** Without `Sqlite:AllowWrites`, the provider doesn't declare Edit Data, Import CSV, the copy within SQLite, and SQLite as the target of a copy from another type. So the UI never offers what would fail.

21. **Each feature is declared in the step that builds it,** as for SQL Server and MySQL.

## Behaviour by feature

Where nothing is said, SQLite behaves as PostgreSQL does in `docs/api.md`.

### Connect and tree (2.13a)

- **Connect dialog:** a fourth entry, "SQLite", only when the instance has a folder. No host, port, user, password or encryption fields, and no Save.
- **Databases:** the folder's files, by name, with their extension (`sakila.db`). A file whose name is longer than a database name may be is left out. An empty file is not listed.
- **Tree:** Tables and Views. No Procedures and Functions folders: SQLite has neither. No schemas, as for MySQL (`hasSchemas`). Views stands next to Tables.
- **Table definition:** columns with the type as declared, primary key, foreign keys, unique and check constraints, indexes. SQLite's own tables (`sqlite_…`) come last. The types are as declared; SQLite gives its common names in capitals (`int` is `INT`) (*tried*). Constraints come from the `CREATE TABLE` text; one without a name shows what it is about.
- **A file that is damaged, or not a database after its header,** shows SQLite's message when it is opened; the others are not affected.
- **A file in WAL mode:** without a `-wal` next to it, it is opened as one that doesn't change (`immutable=1`), in every folder. With a `-wal` and a `-shm` it is opened in the normal way. A `-wal` without a `-shm`, and the `-journal` of an interrupted change, are errors, because the file alone would show old or half-changed data (*tried*).

### Running scripts (2.13b)

- Decisions 14, 15, 17 and 18.
- **Read-only folder:** a statement that writes fails with SQLite's message, "attempt to write a readonly database" (*tried*). Temporary tables work (*tried*).
- **Several result sets,** one per statement that returns rows.
- **A run over `Sqlite:MaxConcurrentQueries`** waits, and a notice says so. When as many wait as may run, the next is refused.
- **A file that isn't in WAL mode** can't be written by its own program while a statement reads it (*tried*). Documented, with `MaxRunSeconds` as the remedy.

### Errors, messages, editor (2.13c)

- **Errors:** SQLite's message, with SQLite's extended number, except the number 1, which says nothing (`near "frm": syntax error`, `Error 2067: UNIQUE constraint failed: …`). A hint of ours where this server is the reason: a read-only file, a refused action, a locked file, the limit of a pattern, SQLite's own "out of memory".
- **An error with a user's file has a type of its own,** `SqliteFileException`. The app's own database throws the driver's `SqliteException`, which the describer doesn't answer for. Everything the provider does with a file throws the first.
- **The place:** the driver's library has the call (`sqlite3_error_offset`) without offering it, so the provider calls it directly (*tried* on Windows and Linux). It gives the place of syntax errors, unknown columns and functions and more, but not of a missing table, nor of an unknown column in a join's `ON`. A function that is missing in the file's own text (an index on a function of the program that made the file) gets a place in that text from SQLite, so the provider leaves it out (`unknown function: …`). Every other place was right (*tried* with about 250 statements). For a statement that ends too early it is the statement's end. If a later library lacks the call, the Error tab names the statement and its line only.
- **Messages:** rows and times. SQLite sends no notices. The changed rows are the statement's own, not those of its triggers.
- **Which errors are refusals** (for the demo's count): a write to a read-only file, a denied action, a value over the limit, a run ended by a limit. Not a locked file and not "This server is busy": they depend on others.
- **Editor:** a language of our own, `sqlite`: SQLite's keywords, functions and types, and names in `"…"`, `` `…` `` and `[…]`. No package has one (*tried*).

### Sample database (2.13d)

- Two files: `sakila.db`, and `demo.db` with the table `measurements` and its million rows. Made and checked when the image `docker/sample-db-sqlite` is built. Sakila is jOOQ/sakila's SQLite port (BSD-2-Clause), at the commit of the MySQL sample, with the same rows (*tried*).
- In Compose they are there without a profile, read-only: a container copies them into a volume at every start and ends, so no server runs and no memory is used. `MDBNAV_SQLITE_FOLDER` puts a folder of the user's own in their place.
- The app's image has no samples in it, and the public demo's setup takes all of this out again (*tried*: its configuration is the same text as before).

### Scripts from the tree (2.13e)

- **Definitions are the text SQLite keeps for each object** (*tried*): as typed, without what stood before the name, and as `ALTER TABLE` has changed it. The app adds the semicolon where it isn't swallowed by a comment, and checks with its own splitter that each text is one statement; otherwise the script is a comment.
- **A table** with its indexes and triggers. **A view** with its triggers, dropped and made again in one transaction, since SQLite can't replace one. There is no script that changes a table.
- **`DROP TABLE` deletes the table's rows first, and other tables' foreign keys act on it** (*tried*), so the script names the tables that lose or change rows, `ON UPDATE` keys to changed columns included, and says that their triggers run too. Whether SQLite refuses the `DROP` is told by the names of its own and the inner tables, compared with SQLite's answers in a test. It isn't asked: preparing a `DROP` compiles what hangs on the table by foreign keys, and a view in place of `sqlite_stat1`, without a limit (*tried*).
- **Insert:** SQLite has no `DEFAULT` among the values (*tried*), so each column's default is written out, and `NULL` where there is none, with a comment where that would stay in a primary key.
- **What the editor would change is a comment:** it makes all line breaks of a script one kind, and turns a lone `\r` into one, where a `--` comment ends that goes on for SQLite, so a crafted default could run a statement (*tried*). The app writes its own lines with `\r\n` when every line break from the file is one, else with `\n`. A comment is: a script with both kinds and a line break inside quotes (*tried*: a trigger would work on another table); one with a lone `\r`, U+2028 or U+2029 anywhere; a select, insert or drop with any `\r`; and one with U+FFFD, which stands for bytes that aren't UTF-8.
- **Tables SQLite makes itself, and virtual tables:** what SQLite or the app refuses is a comment, or has one above it.
- **`"name"` quoting and `LIMIT`,** no schema in front. This build doesn't take an unknown `"name"` for a text (*tried*). A request's schema is always `main`.
- **On a read-only folder too:** a script is a text, which can be read, or run elsewhere. No templates for procedures and functions.

### Autocomplete and the assistant (2.13f)

- **Tables and views with their columns and declared types,** virtual tables too; without SQLite's own and the inner tables of virtual ones.
- **A view's columns cost what its text grows to.** SQLite puts the views it reads in their places, writes out every `*`, and can't be stopped meanwhile: a file of 40 KB took 3.4 GB, twelve views 26 seconds (*tried*). So views and virtual tables are read on a `SqliteWork` with its memory limit, for at most 2 seconds, and only views that a first look at their texts finds small. The others are listed without columns; if only for the moment (no place was free, the 2 seconds were over), the answer says so and the UI soon asks again. The tables are always there. A view may read `sqlite_schema`, `sqlite_sequence` and `sqlite_stat1`.
- **A virtual table can compile a view too,** when it is asked for its columns: full-text search reads the table that `content=` names, and R-tree and full-text search their inner tables. A file of 16 KB took 48 seconds (*tried*). A foreign key to an inner table brings the trigger and the views behind it (*tried*: 4 seconds and 511 MB for 24 KB, up to 72 seconds with more). So only a `SqliteWork` asks a virtual table, its limits are the guard, and foreign keys, triggers and views are switched off on its connection (`SqliteVirtualTable.SwitchOff`); autocomplete switches the views on again before it asks those. No user's statement runs on such a connection. Edit Data, import and copy ask a table on the connection that they go on with (`SqliteEditTable.Read`), so there all three are switched on again before anything else runs (2.13i). A simple filter comes before that, so that no place is held for long: FTS5, R-tree and geopoly are asked unless one of their inner tables is a view (for R-tree also `sqlite_stat1`), FTS3 and FTS4 only without `content=` or with an ordinary table or a view there (from a view SQLite may not take the columns, so then the table needs its own), `fts4aux` and `fts5vocab` always, any other module never (*tried*, what each reads). Nor is one asked whose settings or nodes have a computed column: starting the module would run its functions. Rows of `sqlite_schema` that SQLite doesn't write end it for the whole file: with a `type` in another spelling only ordinary tables are asked, and with a name that is there twice, is a blob or has a zero character none. A name with bytes that aren't UTF-8 is never asked. Whatever doesn't begin with `CREATE TABLE`, as SQLite writes it (*tried*, also after `CREATE TABLE … AS` and renaming), counts as virtual (`SqliteVirtualTable`). **Every later step that asks a table for its columns calls `SqliteVirtualTable.NeedsWork` first, and asks on a `SqliteWork` when it says so.**
- **SQLite's functions and keywords are a list in the UI,** which a test compares with the library.
- **Names are quoted with `"` where needed:** for 65 of SQLite's 147 keywords (*tried*), `TRUE` and `FALSE`, and names with anything but letters, digits, `_` and `$`.
- **In a trigger** `new` and `old` have the columns of its table.
- **The assistant** is told "SQLite" and its version, what SQLite lacks (date types, procedures, variables), what this app refuses, and whether files can be changed. Only names and types go out, as for the other types, without names over 128 characters or with line breaks, and without a view's columns whose name isn't a plain one: SQLite calls those by their expression, with the texts in it. A table made with `CREATE TABLE … AS SELECT` can have such names too, so its columns with a quote in the name stay out as well. The prompt says where columns are not known or left out.
- What was tried: [the 2.13f plan](../plans/2.13f-autocomplete-assistant.md#what-was-observed).

### ER diagram (2.13g)

- From the foreign keys, as for the other types, with their limits: 200 tables, 20,000 columns.
- **Virtual tables are not drawn,** nor the tables that full-text search (FTS3, FTS4, FTS5), R-tree and geopoly keep their data in. Those are told by their names, so a user's own table named like one is left out too. Virtual tables can't have foreign keys, and reading the columns of one whose module this build doesn't have is an error (*tried*).
- **A table whose name isn't valid UTF-8** is in the tree, but not drawn: nothing can ask for it by that name.
- **SQLite accepts a key to anything** (*tried*): one whose table or column doesn't exist is left out. A key that names no columns goes to the primary key.
- A key's name is only in the `CREATE` text; many keys have none.
- **Names cost once for each key:** SQLite compiles the whole list of a table's keys with the names in every row. A file of 1.2 MB, 20,000 keys at a column with a name of a million characters, took 19 GB (*tried*). A table that could need more than about 100 MB isn't asked for its keys, here and in the `DROP` script, and both say so (`SqliteForeignKeys`).
- What was tried: [the 2.13g plan](../plans/2.13g-er-diagram.md#what-was-observed).

### Plan viewer (2.13h)

- `EXPLAIN QUERY PLAN` gives a tree of steps ("SCAN child", "SEARCH t USING INTEGER PRIMARY KEY", *tried*) without costs, row counts or times. It doesn't run the statement, and changes nothing on a file that may be written either (*tried*).
- Shown as a plain tree in SQLite's words, without the columns for rows, cost, time and share. Marked: scans of a whole table or index, indexes that SQLite builds for the one statement, sorts, and lists for `DISTINCT`. A sentence says what a step does; a text the app doesn't know is shown as it is. Instead of the JSON, the raw view has the text that the `sqlite3` program prints.
- The steps of the triggers that a change fires, and of `ON DELETE` and `ON UPDATE`, are shown too: a switch of SQLite's lists them (*tried*). Of the foreign keys, only the search for rows that refer to the changed ones is listed, not the lookup of the row that a new key points to (*tried*).
- `SCAN x` can also be a subquery or a WITH query, and with an alias SQLite's text doesn't tell which (*tried*). The mark's sentence says so.
- **No Explain Analyze:** SQLite has nothing like it. The button isn't there, and the API refuses it.

### Edit data (2.13i)

- Only with `Sqlite:AllowWrites`. A script and Apply open the file to write; everything else stays read-only.
- Tables with a primary key. Not by SQLite's row number: `VACUUM` changes it, a deleted row's is used again, and columns can hide it (*tried*). A row with `NULL` in its key makes the loaded rows read-only; a filter leaves it out.
- A value's text tells its type where the column doesn't: `x'…'` for a blob, `'5'` for a text in a column without a type. A text that SQLite would turn into another number (`00501`) is refused. What is shown and saved again is always the same value.
- The filter is one condition with closed brackets, quotes and comments, on a read-only connection with a query's limits.
- Apply takes the write lock first and is one transaction. Each statement must change exactly one row.
- A disk reserve, the limits for a file's definitions, the `PRAGMA`s that may be set, and Compose: [the plan](../plans/2.13i-writing-edit-data.md#2-decisions).

### Import CSV (2.13j)

- Only with `Sqlite:AllowWrites`.
- New columns are `text`, `integer`, `real` or `boolean` (1 and 0). Dates are `text`: a column declared `date` is one for numbers to SQLite, and compares wrongly with a text (*tried*). SQLite has no exact decimal type: a column with a number that would lose digits as a floating-point value starts as text, and so does one with phone numbers that begin with a `+`. Where the user picks a type for numbers all the same, the `+` is dropped.
- No value changes silently: a value that SQLite would store as another one ends the import with its line and column, in an existing table by the declared type of the column.
- The provider's own queries name the catalog's functions as `temp.pragma_table_xinfo` and the like. Without `temp.`, a table of the file with such a name would be read in the function's place, and the tree, Edit Data and the import would fail for the whole file (*tried*).
- `CREATE TABLE` and all rows are one transaction. Each row is a statement of its own, so an error always has its line. The upload is not stored: while it arrives, the file is locked for writers, for at most 5 minutes of waiting.
- Writing the rows (`SqliteTableFill`, `SqliteRowPipe`) is made to be used by the copy as well: [the plan](../plans/2.13j-import-csv.md#for-213k).

### Copy (2.13k)

- SQLite's two halves for 2.11: its reading half always (`CopyToOtherTypes`), its writing half with `Sqlite:AllowWrites` (`CopyFromOtherTypes`), and with it the copy between SQLite tables (`CopyTable`). Where files may only be read, the menu has Copy Table… as soon as a server of another type is connected.
- **A column can hold values its declared type doesn't promise.** 2.11's rule covers it: a value that doesn't fit stops the copy and names the column. **The review looks at the values first,** for two seconds: looking at a million rows took 3.5 to 7.4 seconds (*tried*). A value that would stop the copy blocks it; when the time wasn't enough, the review says how many rows were seen.
- **The declared type decides by its words,** not by SQLite's rule, which finds `INT` in `POINT`: [the shared types](copy-across-types.md#the-shared-types). A type that says nothing, or none, goes as text, and the review calls it a loss, because a number becomes its text.
- **Dates** are read in the forms that SQLite's date functions take, with a blank or a `T`, without seconds, with `Z` or an offset. A number in a date column (seconds since 1970, a Julian day) stops the copy: nobody can tell which it is. A new table's dates are `text`, as in an import.
- **SQLite to SQLite** keeps the declared types as written: the new table is made from the source's own `CREATE TABLE`, without its foreign keys, which could refer to tables that the other file doesn't have. Checks, unique constraints, collations and generated columns come along (*tried*). Indexes and triggers don't, as within the other types.
- **Between two files** one thread has both open and one place: attaching is forbidden, and two copies that each had one place could wait for the other's second one for ever. The source is closed before the target is saved, so two copies in opposite directions both end (*tried*).
- **The target file is locked only when the first rows are there,** and a source that then sends nothing for a minute ends the copy.
- Table names up to 128 characters. SQLite has no limit of its own; the dialogs need one.

### Public demo (2.13l)

- **Guests don't get SQLite** (the owner, 2026-12-24). Everything else in the demo runs in a server of its own; SQLite runs inside the app, and anybody can become a guest.
- To offer it later: SQLite in a process of its own (a later idea in the roadmap), a read-only sample for guests, opened by the server as the other samples are, and a log of the statements guests run, which the other samples' servers write themselves.
- The measurements: [the 2.13b plan](../plans/2.13b-run-scripts.md#what-was-observed). A guest could make the app's own database fail for some seconds, again and again, with a statement written to use memory (decision 15). Only a worker process would rule that out. With one or without, `Sqlite:MaxConcurrentQueries` 1, since the demo has four workers, and a `Sqlite:MaxValueBytes` of 1 MB or less.
- `compose.demo.yaml` and a check in CI keep SQLite out of the demo (2.13d), and the API refuses a guest's connect (2.13a).

## Contract changes

All are additive.

| Where | Change | Step |
|---|---|---|
| `ServerType`, the API's server type names | New `SQLite` | 2.13a |
| `ServerTypes` | New `UsesNetwork`. `DatabaseConnector` then asks no guard, passes no addresses, and refuses a host, port, user or password | 2.13a |
| Connect request and its validator | For SQLite: host, user and password empty, port 0, no encryption choice | 2.13a |
| `POST savedConnections`, `PUT savedConnections/{id}` | `400` for SQLite | 2.13a |
| `GET auth/settings` | `sqliteEnabled` | 2.13a |
| Connect result | `encryption` is null for SQLite | 2.13a |
| Connect and reconnect as a demo guest | `403` for SQLite | 2.13a |
| `sqlDialect.ts` | New `usesNetwork: false` and `hasRoutines: false`; port and encryption stay, without a meaning for SQLite | 2.13a |
| Settings | New `Sqlite:Folder` (empty: off; 2.13a), `Sqlite:MaxConcurrentQueries` (2), `Sqlite:MaxValueBytes` (10,000,000), `Sqlite:MaxMemoryBytes` (268,435,456) | 2.13a, 2.13b |
| `Notice` | Can come before the first `StatementStarted`: waiting for a free place | 2.13b |
| Plan column's `dataTypeName` | `sqlite-json`: the steps as a list of `{ id, parent, detail }` | 2.13h |
| `sqlDialect.ts` | `hasAnalyze: false`: no Explain Analyze | 2.13h |
| Settings | New `Sqlite:AllowWrites` (`false`) | 2.13i |
| `TableCopyLimits.NameMaxLengthOf`, `sqlDialect.ts` | 128 for SQLite | 2.13j |

Nothing changes in the app's own database. Compose mounts a folder at `/app/sqlite` and sets `Sqlite__Folder` (2.13d); the app's image stays as it is.

## Testing

- **No Docker for SQLite.** A test makes its own files in a temporary folder.
- **Unit tests:** a new project `tests/MDBNavigator.Providers.Sqlite.Tests`: the folder's list, the cutting of scripts, cell values, the error describer, quoting, the copy and import SQL.
- **API tests** `Sqlite<Feature>Tests`, with a temporary folder as `Sqlite:Folder`.
- **Every way out of the folder is a test** (2.13a, and again for each step that opens connections): `ATTACH` in its forms, `VACUUM INTO`, `load_extension`, names with `..`, absolute names, links, the app's own database.
- **Stop and each limit** (2.13b): an endless query, a huge value, a temporary table that grows, more runs than the cap.
- **Architecture tests:** the new projects; Microsoft.Data.Sqlite stays out of the pure projects.
- **UI unit tests** for the dialect and the connect dialog without fields. The accessibility scan covers that dialog.
- **CI** runs all of it; nothing new to start.
- **The tests of the other types pass unchanged** after every step.

## Steps

Each step ends with a working app, green tests and its docs updated. One commit per step on `2.13-sqlite`.

| Step | Contents | Needs |
|---|---|---|
| **2.13a** Connect and tree | Provider project, the settings, the folder's list, the locks of decision 12, a connection without a network; connect dialog, tree, table definition; test projects, CI | – |
| **2.13b** Run scripts | A thread per run, Stop, the limits of decision 15, results with a type per cell | a |
| **2.13c** Errors, messages, editor | Error describer, the place of an error, the editor's language | b |
| **2.13d** Sample database | Sakila as a SQLite file, in Compose | a |
| **2.13e** Scripts | Script generator and templates | b |
| **2.13f** Autocomplete, assistant | Completion schema, quoting, prompts | c |
| **2.13g** ER diagram | Tables and foreign keys | a |
| **2.13h** Plan viewer | `EXPLAIN QUERY PLAN` as a tree | c |
| **2.13i** Writing, and Edit Data | `Sqlite:AllowWrites`, the features by setting, rows, review script, apply | b |
| **2.13j** Import CSV | Types, one transaction, the failing line | i |
| **2.13k** Copy | SQLite's two halves for 2.11 | i, and 2.11 |
| **2.13l** Demo and docs | The owner's decision about guests: not for now. README, the roadmap, the start page's text | all |

## How the steps are built

As in 2.8 ([how](sql-server.md#how-the-steps-are-built)): an Opus agent writes the plan, a second agent reviews it, a Sonnet agent writes the code, an agent runs the checks, a fresh agent reviews the code, and the step is committed on `2.13-sqlite`.

A step stops and waits for the owner when:

- a question touches decisions 1–8;
- a check still fails after two rounds of fixes;
- a test of another database type would have to change;
- the step is 2.13l.

**Before 2.13a:** 2.11 is merged into `master`, and `2.13-sqlite` starts from there. This spec is on `master` already; the branch's first commit is `CLAUDE.md`, naming the branch as the next exception to "never commit" and linking this spec.

## Risks

| Risk | What we do |
|---|---|
| A heavy query slows the app for everyone: it runs in the app's process, which in the demo has one CPU. | The limits of decision 15 and `MaxRunSeconds`. Measured in 2.13b: the app keeps answering with one core. Left: a single step of some seconds that Stop doesn't reach (about 9 at worst, as far as found). Demo guests don't get SQLite (decision 6). |
| A sort fills the disk with temporary files. | Nothing temporary is written to the disk (decision 15). |
| A statement written to use memory makes the app's own database fail for some seconds. | SQLite's memory limit keeps the app alive, and nothing is half-written (decision 15). It can be repeated, so an instance with strangers shouldn't offer SQLite before there is a worker process. |
| A fault in SQLite on a damaged file ends the whole app. | The files are the administrator's. SQLite is among the best-tested libraries there are. Looked at again for upload. |
| A way out of the folder that the tests didn't think of. | Two locks of SQLite's own for attaching, a list of allowed `PRAGMA`s instead of a list of forbidden ones, and no keyword scanning to get around. Tried in 2.13a: see its plan's table. |
| A file is replaced or deleted while a query reads it. | On Linux the query goes on with the old file; on Windows the replace fails. Documented. |
| SQLite's loose types meet the exact shared types of 2.11. | 2.11's rule: announced, or the copy stops and names the column. It will come up more often here than with the other types. |
| A script that never commits holds the file's write lock. | Rolled back at the end of the run (decision 17); `MaxRunSeconds` ends a run that doesn't end. |

## Later

- **Upload and download of a private copy** (decision 1). Then files come from strangers: SQLite's settings for untrusted files, a check of the file before use, storage and size limits per user, and the question of a worker process again.
- **A worker process for SQLite** (roadmap, Later ideas). Without it demo guests don't get SQLite (decision 6).
- **An Excel file as a database** (roadmap, Later ideas) loads its sheets into a temporary SQLite database, and builds on this step and on upload.
- **Several folders,** each with its own name and its own switch for writing.
- **Creating a new database file.**
- **`VACUUM`,** as an action of its own that the provider runs itself.

## Facts tried

More, for opening files, links, WAL mode and `PRAGMA`s, on Windows and Linux: [the 2.13a plan](../plans/2.13a-connect-tree.md#what-was-observed) and, for running scripts, [the 2.13b plan](../plans/2.13b-run-scripts.md#what-was-observed); for writing, [the 2.13i plan](../plans/2.13i-writing-edit-data.md#what-was-observed), for many rows in one transaction, [the 2.13j plan](../plans/2.13j-import-csv.md#what-was-observed), and for copies, [the 2.13k plan](../plans/2.13k-copy.md#what-was-observed).

Run on 2026-12-23 with Microsoft.Data.Sqlite 10.0.16 (SQLite 3.54.0) on Windows, .NET 10, connections opened without a pool.

| What | Result |
|---|---|
| `INSERT` on a connection opened read-only | Refused: "attempt to write a readonly database". |
| `VACUUM INTO '<path>'` on a read-only connection | **Wrote the file.** |
| `ATTACH '<another file>'` on a read-only connection | **Worked,** and read the other file's table. Attaching a file that doesn't exist failed, and made none. |
| `CREATE TEMP TABLE` and an insert into it, read-only | Allowed. |
| `load_extension()` | "not authorized". |
| `readfile()`, `writefile()` | "no such function". |
| Attached-databases limit set to 0, then `ATTACH`, `ATTACH 'file:…?mode=rw'`, `VACUUM INTO`, and plain `VACUUM` on a writable connection | All refused: "too many attached databases - max 0". No file was made. Temporary tables still worked. |
| An authorizer that denies attach, then `ATTACH`, `VACUUM INTO` | Both refused. The authorizer was asked with the path. No file was made. |
| An authorizer, then `PRAGMA query_only = 0` | The authorizer was asked, with the name and the value. |
| `PRAGMA writable_schema = on` and an update of `sqlite_schema`, before and after defensive mode | Before: worked. After: "table sqlite_master may not be modified". |
| `sqlite3_interrupt` from another thread, 1,000 ms into an endless query | Ended at 1,018 ms with "interrupted". The connection answered the next query. |
| `SqliteCommand.Cancel()` 1,000 ms into the same query | **Nothing:** it ran until it was interrupted at 3,000 ms. |
| `ExecuteScalarAsync` with a token cancelled at 1,000 ms | **Nothing,** the same. |
| A progress handler that returns "stop" after 1,000 ms | Ended at 1,001 ms. |
| The length limit at its default | 1,000,000,000 bytes. |
| The length limit set to 10 MB, then `zeroblob(50000000)` and a `group_concat` that grows past it | Both refused: "string or blob too big". `zeroblob(5000000)` passed. |
| `PRAGMA temp.max_page_count = 256`, then a temporary table filled with a million rows | "database or disk is full"; the table had no rows afterwards. |
| The same cap, then a sort of 2,000,000 generated rows of 100 characters, without a temporary table | **Went through,** in 5 seconds. |
| `sqlite3_complete` on a `CREATE TRIGGER` up to the first `;` of its body, and up to its `END;` | Not complete, and complete. A `;` inside a string doesn't end a statement. |
| One command with a `CREATE TRIGGER` (two statements in its body) and two `SELECT`s, through the driver | The trigger was made, and two result sets came back. |
| The raw library's calls | There: interrupt, limit, authorizer, progress handler, `sqlite3_complete`, database configuration, a column's declared type. **Missing:** `sqlite3_error_offset`; the native library has it, and calling it directly works (2.13c). |
| A column declared `date` with a text in one row and a number in the next | Came back as a text and as a number. The driver names the column's type as declared (`date`, `numeric`), or `INTEGER`, `TEXT`, `BLOB` for an expression. |
| The texts '7', '5', '5' bound into an `integer` column, a `text` column and one without a type | Stored as an integer, a text and a text. |
| `sqlite_schema.sql` of the trigger | The `CREATE` text as typed. |
| `EXPLAIN QUERY PLAN` of a join with a sort | Rows of `id`, `parent`, `notused`, `detail`: "SCAN child", "SEARCH t USING INTEGER PRIMARY KEY (rowid=?)", "USE TEMP B-TREE FOR ORDER BY". |
| `PRAGMA foreign_keys` on a new connection | 1: this build checks foreign keys by default. |
| The functions in `pragma_function_list` | 168 names. |
| A read while another connection has an open write transaction (journal mode `delete`) | Worked, and saw the rows from before it. |
| A second writer meanwhile, with a timeout of 1 s | "database is locked" after 1.1 s. |

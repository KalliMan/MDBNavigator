# Copy a table across database types

How MDBNavigator copies a table from one database type to another (PostgreSQL, MS SQL Server, MySQL and MariaDB, since 2.13k SQLite, and since 2.21l Oracle), and how the work is cut into steps. This covers roadmap step **2.11** (2.11a–2.11k). Each step gets its own plan in `docs/plans/2.11x-*.md`, written just before it is built; this spec is what every plan must agree with. A plan that needs to change something here says so in its Decisions section, and the spec is changed in the same step.

Status: written 2026-12-23. Decisions 1–5 are the owner's. The rest is the planner's proposal, which the owner reviews with this spec while the first steps are built; a change goes into the steps that follow. Built: 2.11a–2.11k, 2026-12-23 and 2026-12-24.

**How sure the facts are.** They come from the three servers' manuals and from this project's own copy and import code (2.5, 2.7, 2.8l, 2.8m, 2.10k, 2.10l). Nothing here was run against a server for this spec. A point marked **(check)** is one the documents don't settle; the plan of its step tries it on real servers before it decides, and corrects this spec if needed.

- [Goals](#goals) and [non-goals](#non-goals)
- [Options](#options)
- [Decisions](#decisions)
- [The shared types](#the-shared-types)
- [Behaviour](#behaviour)
- [Contract changes](#contract-changes)
- [Testing](#testing)
- [Steps](#steps)
- [How the steps are built](#how-the-steps-are-built)
- [Known limits](#known-limits) and [what was found in existing features](#found-in-existing-features-not-changed)
- [Risks](#risks)
- [Later](#later)

## Goals

- **A table goes from any connected server to any other,** whatever their types: as a new table, or as rows added to an existing one.
- **The user sees what will happen before anything is written:** every column's type on the target, and everything that has no exact match there.
- **No value changes silently.** A difference is either named in the review, by type, before the copy starts, or it stops the copy and names the column.
- **Nothing is written unless everything is,** as for a copy within one type.
- **A later database type costs one translation, not one per pair:** SQLite (2.13) and MongoDB (2.16) add their own two halves and can then copy to and from all the others.
- **Copies within one type do not change.** Their tests pass unchanged after every step.

## Non-goals

- Defaults, computed and generated columns as such (their values are copied, as plain columns), indexes, unique constraints, foreign keys, checks, triggers, collations, comments, partitions. All but the last three are expressions in the source's own SQL dialect, or depend on other tables.
- Views, procedures and functions: Convert to… (roadmap 2.12, with the AI assistant; [plan](../plans/2.12-convert-with-ai.md)).
- Several tables at once (built as 2.14a).
- Choosing another target type for a column in the review. The script of the review can be changed and run by hand, and the rows then added to that table.
- Keeping two tables in step (replication, change capture).
- MySQL to MariaDB and back: they are one server type here, and their copy is 2.10k's.

## Options

How a table gets from one type to another:

| Option | What it means | Why (not) |
|---|---|---|
| **A. A shared set of types in the middle** | Each provider gets two halves: one reads a table as shared column types and values, one writes a table from them. | **Chosen.** Three types need six halves; a fourth adds two. Each half is tested by itself. |
| B. One translation per pair | The PostgreSQL copier learns to read SQL Server and MySQL, and so on. | Six directed pairs today, twelve with SQLite, twenty with MongoDB. What the roadmap rules out. |
| C. A script | Generate `CREATE TABLE` and `INSERT` statements for the target, and let the user run them. | No transaction around a big table, no progress, slow, and the browser would hold the rows. The review offers the `CREATE TABLE` part as a script; the rows don't go that way. |

## Decisions

### The owner's

All of 2026-12-23.

1. **2.11 is part of the open-source project.** It is not held back for a separate edition.
2. **Demo guests get the review and the script, not the copy.** The demo's databases are read-only. A guest can pick a server of another type, see what the table would become there, and open its `CREATE TABLE` statement as a script; as with Import CSV, nothing is written.
3. **A new table gets** its columns with translated types, `NOT NULL`, the primary key, and automatic numbering (identity, auto-increment) where the source has it. Nothing else ([non-goals](#non-goals)).
4. **Built by agents, committed on a branch.** Each finished step is committed on `2.11-copy-across-types`, one commit per step, never on `master` and never pushed. The owner reviews and merges.
5. **The steps run one after another without a question in between,** except where [How the steps are built](#how-the-steps-are-built) says a step stops.

### The planner's

6. **Two halves per provider, around one shared set of types** (option A).
   - **The reading half** describes a table as shared columns and gives its rows as shared values. It knows nothing of where they go.
   - **The writing half** says what a table of shared columns becomes on its server, makes it or takes an existing one, and writes the rows. It knows nothing of where they come from.
   - The Workbench module joins a reading half to a writing half. No provider references another.

7. **The shared types are few and exact** ([the table](#the-shared-types)). A type is in the set when at least two of the three servers have it with the same meaning. Everything else travels **as text**, in the form its own server writes it, into a text column, and the review says so.

8. **Values travel as text, one fixed form per shared type.** Not as .NET values: a `decimal` there has 28 digits where PostgreSQL's has no limit, a `DateTime` knows no year 0 or `infinity`, and each driver has its own idea of the rest. The writing halves already take text: it is how Import CSV fills a table on all three servers, with checks that refuse what a column can't hold exactly.

9. **Announced or refused, never silent.** Every way a copy can differ from its source is one of two kinds:

   | Kind | What happens | Examples |
   |---|---|---|
   | **Known from the types** | The review names it. Copy accepts it. The result repeats it. | A column stored as text. A seventh digit of a second that the target doesn't keep. An offset the target doesn't keep (the moment stays the same). JSON kept by its value, not character by character. A `char(n)` that becomes a `varchar(n)`. A column that can't be copied at all. |
   | **Depends on the values** | The copy stops at the first such value, names the column, and nothing is written. | A number too big for the target's type. A date the target's calendar doesn't have. `NaN` or `Infinity` where the target has none. A text with a character the target can't store. A text longer than the target's column (append). |

   The review also says which columns *can* stop the copy this way, so a stop is no surprise.

10. **Within one type nothing changes.** Two connections of the same type keep the copy of 2.5, 2.8l and 2.10k, which keeps more (defaults, generated columns, the exact types). The path across types is taken only when the types differ. MySQL and MariaDB count as one.

11. **The review is a request of its own, and the copy doesn't trust it.** `POST tableCopy/review` reads both catalogs and writes nothing. The dialog shows its answer; Copy is enabled after it. The copy then works everything out again from the catalogs: no type, name or SQL text ever comes from the browser's copy of a review. If the source table changed in between, the copy is of the table as it is then.

12. **The source is only read,** in one consistent picture where its server gives one, by the means the copy within its type uses (a snapshot transaction on PostgreSQL and MySQL; `SNAPSHOT` on SQL Server when the database allows it; when not, the review and the result say so). On PostgreSQL the table is locked first, as every query locks it: otherwise a table that is truncated or rewritten at that moment would look empty. On SQL Server the snapshot begins with a statement that touches the table, for the same reason. On MySQL and MariaDB a `SELECT` without rows comes first: from then on nobody can change the table's definition, and the picture is that of the one `SELECT` that reads the rows.

13. **The target is written all or nothing, by the means it already has:** one transaction on PostgreSQL and SQL Server; on MySQL and MariaDB a new table under a temporary name that is renamed at the end, or one transaction for an existing table ([MySQL spec](mysql.md), decision 13). The writing halves reuse the code of Import CSV and of the copy within one type; there is no second way of being all or nothing. `OutcomeUnknown` means what it means today.

14. **It runs like every copy:** the same `POST tableCopy`, the same two workers, the same progress and finish messages, Stop, `Idempotency-Key`, and the limit of running queries per user.

15. **Two features, because a provider can have one half without the other.** `CopyToOtherTypes`: its tables can be read as shared types. `CopyFromOtherTypes`: it can write them. The dialog offers a server of another type only when the source's provider declares the first and the target's the second. SQLite declares only the first unless its files may be changed (2.13k).

16. **Names are kept as they are,** letter case included, and always quoted. A table or column name that the target can't hold (too long, or with a character it refuses) is named in the review, and Copy stays disabled. Appending matches columns by name: the same one, or else the only one that differs only in case, as SQL Server's copy does.

17. **Texts of a new table are Unicode** (`nvarchar` on SQL Server, `utf8mb4` on MySQL and MariaDB), with the target's default collation. The length of a `varchar(n)` stays `n`. The servers count it differently (PostgreSQL and MySQL in characters, SQL Server's `nvarchar` in pairs of bytes, so an emoji counts twice there); a value that doesn't fit for that reason stops the copy, which is rare, instead of every column being made twice as wide.

18. **The primary key is made after the rows,** as today; on MySQL and MariaDB with the table, as today there. Where the target can't make it (a text or bytes without a length, or JSON; a key whose longest value is over 1,700 bytes on SQL Server or 3,072 on MySQL and MariaDB, where a character counts four), the review says that the table gets no key, and why. On SQL Server a key of up to 900 bytes is clustered, as usual, and a wider one nonclustered, which the review says. PostgreSQL makes every key, but refuses one with a value over about 2,700 bytes: the review says so, and the copy fails. The target compares texts by its own rules: two keys that differ only in case or accents on the source can be one key on the target, and then the copy fails with the target's own error, and nothing is written.

19. **Automatic numbering** (decision 3) is one flag of a shared column: "the server numbers this column". In PostgreSQL that is an identity column, and one whose default is the next number of a sequence, whoever owns the sequence. In MySQL and MariaDB it is `AUTO_INCREMENT`, in MariaDB also a default that is the next number of a sequence; a `bigint unsigned` can have it, which is a `Decimal(20,0)`. A new table gets `GENERATED BY DEFAULT AS IDENTITY`, `IDENTITY` or `AUTO_INCREMENT`. The copied rows keep their numbers, and the next number is the highest plus one, at least 1 (on a MySQL or MariaDB server with `auto_increment_increment`, the next one of its series). The source's own next number, its start and its step are not carried over; the review says so, for the step when it isn't 1. A column gets the type it would get without the flag. Where the target can't number a column of that kind it is a plain number, and the review says why: its type isn't a whole number (SQL Server also numbers a `decimal` without decimal places); it takes NULL; on SQL Server another column of the table is the identity, of which there can be one, the primary key's first; on MySQL and MariaDB it isn't the first column of the primary key, because these servers number only a column with an index, and a new table gets no other. It is the last step before the demo, so everything else works without it.

20. **Row errors name the column, and the row by its primary key** when the table has one, else by its number in the copy. The number also names a row whose problem only the target's server can see after the last row has come (on SQL Server a character that a `varchar` column's character set lacks, or a text that isn't XML). The value itself is shown to the user and never logged, as everywhere.

21. **Speed is measured, not promised.** Each writing step copies the million rows of `demo.measurements` from a server of another type and writes the time into its plan and into this spec. Text in the middle costs time; if a direction takes more than about a minute on the owner's PC, its plan says why and what was tried.
    - Into PostgreSQL (2.11g, the same rows, the key included): the million rows in 2 to 5 seconds, the 200,000 wide ones in 2 to 4.
    - Into MySQL and MariaDB (2.11i, the same rows, the key included): the million rows in 9 to 15 seconds, the 200,000 wide ones in 16 to 45.
    - Into SQL Server (2.11c, rows made by the test itself, the key included): a million rows like `demo.measurements` in 15 to 16 seconds, 200,000 rows with 13 texts of about 60 characters each in about 9.
    - PostgreSQL to SQL Server (2.11d, through the API, a new table with its key): a million rows with the columns of `demo.measurements` in 14 to 18 seconds.
    - SQL Server to PostgreSQL (2.11g, through the API, a new table with its key): a million rows with the columns of `demo.measurements` in about 4 seconds.
    - With Oracle (2.21l, through the API, a new table with its key, a million rows with the columns of `demo.measurements`): from Oracle to SQL Server in about 26 seconds, to MySQL and MariaDB in 20, to PostgreSQL and SQLite in 11 to 12; into Oracle 23 in 16 to 28 seconds from every type, into 21 in about 35.
    - From MySQL and MariaDB (2.11h, through the API, a new table with its key, the million rows of `demo.measurements`): to SQL Server in 17 to 25 seconds, to PostgreSQL in 5 to 7, on a PC with other work.

## The shared types

A shared column has a name, one of these types, whether it takes NULL, its place in the primary key if any, and the numbering flag. It also carries the source's own type name, for the review.

| Shared type | Holds | Value as text |
|---|---|---|
| `Boolean` | true or false | `true`, `false` |
| `Int16`, `Int32`, `Int64` | whole numbers of 16, 32 and 64 bits | digits, `-` first when negative |
| `Decimal(p, s)` | exact numbers of `p` digits, `s` of them after the point (`0 <= s <= p`); without `p` and `s` when the source sets no limit (PostgreSQL's plain `numeric`) | digits with a `.`; no exponent, no zeros at the end of the fraction |
| `Float32`, `Float64` | floating-point numbers | the shortest text that reads back as the same number (`0.1`, `1E+20`, `-0`); `NaN`, `Infinity`, `-Infinity` |
| `Text(n)` | characters (Unicode code points), at most `n`; without `n` when unlimited | the characters |
| `Binary(n)` | bytes, at most `n`; without `n` when unlimited | hexadecimal digits in capitals, without `0x` |
| `Date` | a day, years 0001 to 9999 | `2026-12-23` |
| `Time(p)` | a time of day with `p` digits of a second (0 to 7), before `24:00:00` | `13:45:07.1234567` |
| `DateTime(p)` | a day and a time, no time zone, years 0001 to 9999 | `2026-12-23 13:45:07.1234567` |
| `Instant(p)` | a moment in time, with the offset it was written in when the source keeps one (at most 14 hours) | `2026-12-23 13:45:07.1234567+02:00`; `+00:00` when the source keeps none |
| `Uuid` | a UUID | 36 characters, small letters |
| `Json` | a JSON value | its JSON text |

Each value has one text, so two texts can be compared: zeros at the end of a second's fraction are left out too (`13:45:07.5`). The exact rules are `SharedValue` in `Providers.Abstractions`. NULL is no text at all. A value that its shared type can't say (a date `infinity` or before year 1, a `numeric` `NaN`, MySQL's `0000-00-00`, a time of 30 hours, half of a surrogate pair in SQL Server's `nvarchar`) stops the copy at the source ([decision 9](#the-planners)).

**What each source type becomes.** Anything not listed goes as text. SQLite, whose types are only words: [below](#sqlite-as-the-source).

| Shared type | PostgreSQL | MS SQL Server | MySQL and MariaDB | Oracle |
|---|---|---|---|---|
| `Boolean` | `boolean` | `bit` | – (`tinyint(1)` holds any small number) | `BOOLEAN` (23) |
| `Int16` | `smallint` | `tinyint`, `smallint` | `tinyint`, `smallint`, `tinyint unsigned`, `year` | `NUMBER(p)` up to 4 digits |
| `Int32` | `integer` | `int` | `mediumint`, `int`, `smallint unsigned`, `mediumint unsigned` | `NUMBER(p)` of 5 to 9 digits |
| `Int64` | `bigint` | `bigint` | `bigint`, `int unsigned` | `NUMBER(p)` of 10 to 18 digits |
| `Decimal` | `numeric` | `decimal`, `numeric`, `money` (19,4), `smallmoney` (10,4) | `decimal`, `bigint unsigned` (20,0). A `bit(n)` is a number too, in the smallest type that holds it: `Int16` to 15 bits, `Int32` to 31, `Int64` to 63, and (20,0) for 64 | other `NUMBER(p, s)`; a negative scale as a whole number with so many more digits; `NUMBER` and `FLOAT` without limits |
| `Float32`, `Float64` | `real`, `double precision` | `real`, `float` | `float`, `double` | `BINARY_FLOAT`, `BINARY_DOUBLE` |
| `Text` | `varchar`, `char`, `text`, `name` (63) | `varchar`, `nvarchar`, `char`, `nchar`, `text`, `ntext` | `varchar`, `char`, `tinytext` to `longtext` | `VARCHAR2`, `NVARCHAR2`, `CHAR`, `NCHAR`, `CLOB`, `NCLOB`, `LONG` |
| `Binary` | `bytea` | `binary`, `varbinary`, `image`, `rowversion` | `binary`, `varbinary`, `tinyblob` to `longblob` | `RAW`, `BLOB`, `LONG RAW` |
| `Date`, `Time`, `DateTime` | `date`, `time`, `timestamp` | `date`, `time`, `datetime2`, `datetime`, `smalldatetime` | `date`, `time`, `datetime` | `DATE` and `TIMESTAMP`, as `DateTime`: a `DATE` has a time of day |
| `Instant` | `timestamptz` | `datetimeoffset` | `timestamp` | `TIMESTAMP WITH TIME ZONE`, `TIMESTAMP WITH LOCAL TIME ZONE` |
| `Uuid` | `uuid` | `uniqueidentifier` | MariaDB's `uuid` | – |
| `Json` | `json`, `jsonb` | `json` (SQL Server 2025; by its name, not tried) | `json` (MariaDB's is a `longtext` with the check `json_valid`, which `SHOW CREATE TABLE` tells) | `JSON` (21) |
| as text | enums, arrays, ranges, `interval`, `timetz`, `money`, `xml`, `inet`, `cidr`, `macaddr`, `bit`, geometric types, `tsvector`, composite types | `xml`, `hierarchyid` (4,000), `sql_variant`, `geography`, `geometry`, `vector` (SQL Server 2025; by its name, not tried) | `enum`, `set`, `inet4` (15), `inet6` (39), the spatial types, `vector` | the interval types, `ROWID` (18), `UROWID`, `XMLTYPE`, `VECTOR` |
| not copied | – (every type has a text form) | encrypted columns, column sets, CLR types of the database's own | types that the app doesn't know | `BFILE`, object types, nested tables, and every other type of somebody's own |

- A PostgreSQL domain counts as its base type, also a domain over a domain. Its `NOT NULL` is kept; its checks are not, and the review says so.
- A PostgreSQL enum goes as text of at most 63 characters, the longest a label can be, so that its column can be a key.
- A column that the login may not read isn't copied, and the review says so. Where PostgreSQL's row-level security hides rows from the login, the review says that only the visible ones are copied.
- A row travels as one piece of text in the app's memory. The reading halves take at most 33,554,432 characters in a row (binary data has two a byte) and stop the copy at a longer one.
- On PostgreSQL the first rows must come within the connection's command timeout (30 seconds) once the copy asks for them; before that the copy waits, without a limit, for the first row the login can see. A row-level security policy that is slow for every row can still run into it; the copy then says so. SQL Server, MySQL and MariaDB have no such limit.
- SQL Server values that the login sees only masked are never copied, nor computed columns of a table that has such values, as in 2.8l.

**What a new table's column becomes.**

| Shared type | PostgreSQL | MS SQL Server | MySQL and MariaDB | Oracle |
|---|---|---|---|---|
| `Boolean` | `boolean` | `bit` | `tinyint(1)` | `BOOLEAN` from 23, `NUMBER(1)` before |
| `Int16`, `Int32`, `Int64` | `smallint`, `integer`, `bigint` | `smallint`, `int`, `bigint` | `smallint`, `int`, `bigint` | `NUMBER(5)`, `NUMBER(10)`, `NUMBER(19)` |
| `Decimal(p, s)` | `numeric(p, s)`; over 1,000 digits `numeric` | `decimal(p, s)`; over 38 digits `decimal(38, s)` with at most 38 places | `decimal(p, s)`; over 65 digits or 30 places the most it has | `NUMBER(p, s)`; over 38 digits `NUMBER` |
| `Decimal` without limits | `numeric` | `decimal(38, 10)` | `decimal(65, 30)` | `NUMBER` |
| `Float32`, `Float64` | `real`, `double precision` | `real`, `float` | `float`, `double` | `BINARY_FLOAT`, `BINARY_DOUBLE` |
| `Text(n)` | `varchar(n)`; over 10,485,760 `text` | `nvarchar(n)`; over 4,000 `nvarchar(max)` | `varchar(n)` up to 16,383 while the row has room (65,535 bytes for all its columns), else `longtext` | `VARCHAR2(n CHAR)`; over 4,000 `CLOB` |
| `Text` | `text` | `nvarchar(max)` | `longtext` | `CLOB` |
| `Binary(n)`, `Binary` | `bytea`, which has no limit | `varbinary(n)`; over 8,000 or without `n` `varbinary(max)` | `varbinary(n)` up to 65,532 while the row has room, else `longblob` | `RAW(n)`; over 2,000 or without `n` `BLOB` |
| `Date` | `date` | `date` | `date` | `DATE`, which has a time of day: 00:00:00 |
| `Time(p)` | `time(p)`, at most 6 | `time(p)` | `time(p)`, at most 6 | `VARCHAR2`: Oracle has no type for it |
| `DateTime(p)` | `timestamp(p)`, at most 6 | `datetime2(p)` | `datetime(p)`, at most 6 | `TIMESTAMP(p)` |
| `Instant(p)` | `timestamptz(p)`: the moment, not the offset | `datetimeoffset(p)` | `datetime(p)` in UTC, at most 6, as Import CSV does: `timestamp` ends in 2038 (MariaDB: 2106) | `TIMESTAMP(p) WITH TIME ZONE` |
| `Uuid` | `uuid` | `uniqueidentifier` | MariaDB `uuid`, MySQL `char(36)` | `VARCHAR2(36 CHAR)` |
| `Json` | `jsonb` | `nvarchar(max)` | `json` | `JSON` from 21; before, a `CLOB` that is checked to be JSON |

- On SQL Server and Oracle a `Text(0)` or `Binary(0)` gets the length 1, the shortest there is, as a `Text(0)` does on PostgreSQL. On SQL Server JSON stays text on every version: that keeps it character by character, and neither Import CSV nor the copy within SQL Server writes its new `json` type.
- A `char(n)` becomes a `varchar(n)`, and its values lose the blanks that only filled them up. The servers pad and compare such values differently.
- Where a row of the table says "at most" or "not the offset", the review says so for the column ([decision 9](#the-planners)).

## Behaviour

Where nothing is said, a copy across types behaves as `POST tableCopy` does in `docs/api.md`.

### The dialog

- The table's menu has two entries since 2026-12-29. **Copy Table…** stays on the table's own server and has no Server field. **Copy Table to Another Server…** lists every other connected server that can take the table: of the source's type, and of another type when both features are there (decision 15). It is greyed out while there is none.
- Above the fields the dialog shows From and To; To follows every choice.
- With a target of another type, the dialog gets a step between the form and the copy: **Review**.
- The review is a table of the columns: name, the source's type, the target's type, and a remark where there is something to say. Above it: what the new table does not get (non-goals), in one sentence. Below it: **Open as script** (for a new table), **Back**, **Copy**.
- The review is asked for again each time: Back drops it, and a change in the form cancels one that is on its way.
- Next to its remarks, a column says which of its values would stop the copy. When something disables Copy, the reason also stands above the table.
- Remarks have three weights: a plain fact ("stored as text"), a loss the user accepts with Copy ("PostgreSQL keeps 6 digits of a second; a seventh is cut"), and a reason why Copy is disabled ("the name is longer than PostgreSQL's 63 bytes").
- **Open as script** opens the target's `CREATE TABLE` statement in a new query tab on the target, with the remarks as comments. Nothing runs by itself.
- The result shows the rows copied, the time, and the remarks again.

### Create

- The table must not exist. It gets the columns, `NOT NULL`, the primary key (after the rows) and automatic numbering (decision 19).
- A column that can't be copied is left out, and the review names it. If it is part of the primary key, the table gets no key.
- A column that the source computes (generated, computed, `rowversion`) is an ordinary column of the new table, with the values it had.

### Append

- Columns are matched by name (decision 16). A source column without a partner is skipped and named, as today. A target column without one is the target's to fill; if it takes no NULL and has no default, the review says that the copy will fail.
- Each pair is checked by type: a pair that can never work (bytes into a number) disables Copy; a pair that works for some values (a `bigint` into an `int`) is allowed, and marked as one that can stop the copy.
- Every value is checked against the target's own column by the rules Import CSV uses for it. Columns the target computes are never written.
- An `Instant` into a column that keeps no offset is stored as its time in UTC, and the review says so.
- Into a table with automatic numbering the copied numbers are kept, and the next number moves past them, as in a copy within one type. In SQL Server and MariaDB the next number of a column whose default takes it from a sequence stays where it is, so a new row can get a number that is taken; the review says so as a loss.

### SQL Server as the source

- The rows come from one `SELECT`: numbers, dates and bytes as they are, every text as its bytes, which the app turns into characters. So nothing depends on the login's language, and nothing is replaced silently. Half of a character in `nvarchar`, and bytes that are no character of a `varchar`'s code page, stop the copy.
- `xml`, `hierarchyid`, `sql_variant`, `geometry` and `geography` go as SQL Server's own text for them. The review says what the text doesn't have: the type of each `sql_variant` value, the number of the coordinate system (SRID).
- Where the database allows snapshots, the copy sees the rows of one moment, and nobody who writes waits for it. Without them it reads as any `SELECT` does, and the review says that rows changed meanwhile may be missing, doubled or half old.
- A table that somebody changes (`ALTER`, `TRUNCATE`, `DROP`, a right or a mask) between the start and the last row stops the copy: "Someone changed the definition of table dbo.x during the copy. Try again."
- Not copied, each with its reason in the review: columns the login may not read or sees only masked, computed columns of a table with such masked columns, encrypted columns, column sets, CLR types of the database's own. Graph tables and external tables can't be copied at all.
- Computed, period and `rowversion` columns are ordinary columns with their values. A computed column that can't be computed for a row, or whose function reads a table that is gone, stops the copy with SQL Server's own error. Of a system-versioned table the current rows are copied, not their history.
- A row-level security policy that hides rows is said in the review when the login may see the policy. When the app sees none, the result says when fewer rows came than the catalog counts, and that a policy can be the reason: a right to the table alone doesn't show its policy. The catalog's count can also be a little ahead while others write.
- An identity, or a default that is the next number of a sequence, counts as automatic numbering (decision 19) for whole numbers.
- Reading the catalog has a time limit of 30 seconds, reading the rows none. Stop ends a wait within moments; a server that doesn't answer to it is left after 3 seconds.

### MySQL and MariaDB as the source

- The rows come from one `SELECT`: texts and bytes as the table has them, everything else as the server's text for it, floating-point numbers as numbers. Bytes that are no character stop the copy.
- **Character sets.** The app reads the Unicode sets itself. Texts of any other set are converted by the server, which writes a `?` for what it can't convert, without an error. So for every set with such codes it also counts, and a text that lost a character stops the copy.
- **Dates and times.** `0000-00-00`, `2024-00-10` and `2024-02-31` stop the copy, and so does a `time` that is negative or has 24 hours or more. A `timestamp` is a moment and is read as one, whatever the time zone of the session is.
- `tinyint(1)` is a number, as everywhere in the app; it goes into an existing `boolean` or `bit` column when it is 0 or 1. A `float` or `double` with a number of digits (`float(7,3)`) is copied as it is stored, which can be more than the server shows. A `char` comes without the blanks at its end. A `year` is a number.
- `enum` and `set` go as text, as long as their longest value. **Spatial types** go as well-known text, which has every digit of the coordinates (MariaDB writes `-0` as `0`), but not the number of the coordinate system (SRID); the review says so, and that MySQL writes the latitude first where the system is a geographic one. A geometry with a coordinate that is no number stops the copy (`NaN` or an infinity; other programs write an empty point like that): MySQL gives NULL as its text, and MariaDB other numbers. So does one with a part without points, which only MariaDB stores. A **`vector`** goes as its numbers, `[1.5,0.1]`, with every digit; MySQL's own text for it has six.
- **One picture.** On InnoDB the copy sees the rows of the moment when it begins to read them, and nobody who changes rows waits for it. MyISAM, Aria, MEMORY and CSV keep others from changing rows while they are read, which the review says. Of any other storage engine it says that rows changed meanwhile may be missing, doubled or half old. Who wants to alter, empty, rename or drop the table waits until the copy ends.
- A table that somebody is changing at that moment is waited for, for the connection's 30 seconds: "Table shop.x is being changed right now. Try again when that is done."
- Not copied, with the reason in the review: columns the login may not read. The catalog hides them; a login with any right to the whole table gets the table's definition, which names them. A login with rights to single columns only doesn't, so the review says that there may be others. When such a column belongs to the primary key, the new table gets no key. MariaDB doesn't tell a login with rights to single columns that there is such a key; the review then says that none is copied.
- Generated and invisible columns are ordinary columns with their values. Of a system-versioned table the current rows are copied, not their history. A sequence, a view and a temporary table are no tables here.
- The server's `max_allowed_packet` doesn't limit what a column gives, but some functions give an empty text or NULL above it. So three things stop the copy when they are longer: a `json` of MySQL, the hexadecimal digits of a `vector`, and a text with a `?` in a character set that has to be checked. Nothing else is limited by that setting, and a value for which the server gives NULL never arrives as NULL.
- Reading the catalog has a time limit of 30 seconds, reading the rows none. A server that doesn't answer to a Stop is left after 3 seconds.

### SQLite as the source

- **What the words of a declared type become,** whole words, in any case, the first line that fits:

  | Shared type | Words |
  |---|---|
  | `Int64` | `int`, `integer`, also with `tiny`, `small`, `medium`, `big` or a number (`int8`) |
  | `Boolean` | `boolean`, `bool`, `bit` |
  | `Float64` | `real`, `float`, `double` |
  | `Decimal(p, s)` | `decimal`, `dec`, `numeric`, `num`, `number`, `money`, `currency`; without limits when none are written |
  | `Text(n)` | `varchar`, `char`, `nvarchar`, `character`, `text`, `clob` and their like; without `n` when none is written |
  | `Binary(n)` | `blob`, `binary`, `varbinary`, `bytea`, `image` |
  | `Instant(7)` | `timestamptz`, `datetimeoffset`, `timestamp with time zone` |
  | `DateTime(7)`, `Date`, `Time(7)` | `datetime`, `timestamp`; `date`; `time` |
  | `Uuid`, `Json` | `uuid`, `guid`, `uniqueidentifier`; `json` |
  | as text, a loss | every other word, no type at all, one of more than 1,000 characters, and `ANY` in a `STRICT` table: a number becomes its text |

- **SQLite doesn't hold a column to its type,** so any other value stops the copy with its row and column: a text in a number column, a blob in a text column, a text longer than `varchar(20)` says, a decimal with more digits, bytes that aren't UTF-8. The review looks at the rows for two seconds and names the first such value of each column.
- Dates are taken as `2024-01-31`, `2024-01-31 13:45`, `2024-01-31T13:45:00.123` and, for a type with a time zone, with `Z` or `+01:00`. Midnight in a `date` column, and a day alone in a `datetime` column, are taken, and the result says so. Numbers in such columns stop the copy.
- `integer primary key` counts as automatic numbering, also without `AUTOINCREMENT`. A generated column is an ordinary one with its values. Virtual tables can't be copied.
- SQLite allows `NULL` in a primary key that isn't `integer primary key`. The column then counts as one that may be `NULL`, and the review names the first such row that it sees.
- One picture: all rows are read in one transaction. Until the last is read, other programs can't save a change to a file that isn't in WAL mode, so a slow target holds them up. A row may have 33,554,432 characters as text, as from every source.

### Oracle as the source

- The rows come from one `SELECT` in a read-only transaction: one picture, and nobody who changes rows waits. A table that was made or altered in the last second or so can't be read in one yet; the app tries again for some seconds.
- **Numbers** have every digit, up to the 40 that a `NUMBER` can have. A `NUMBER(*,0)`, which `INTEGER` is, counts as a whole number of 38 digits; one with more stops the copy. A `FLOAT` is a decimal number in Oracle, so it is a `Decimal` here.
- **Dates and times** are the server's own text for them. A date before the year 1 stops the copy, and so does a 29 February of a year before 1582 that only Oracle's calendar has. A moment comes with the offset that its region had at that moment, also in the hour that comes twice, and the region's name is lost. One in `TIMESTAMP WITH LOCAL TIME ZONE` comes in UTC.
- **Texts:** beside each `VARCHAR2`, `CHAR` and national text the server sends its hash, as in a copy within Oracle, and a text with bytes that are no characters stops the copy. A `CLOB`, which the server itself converts, has no such check, nor has a `LONG`. The blanks that fill up a `CHAR` are left out.
- Intervals, `ROWID`, `XMLTYPE` and `VECTOR` go as Oracle's own text for them: `+05 04:03:02.500000`, `+01-06`, `[1.0E+000,-2.5E+000]`. XML comes with the server's own blanks and line breaks between its elements: none on 23, and on 21 it is indented. A `JSON` can hold dates and binary data, which are plain texts in the copy.
- An identity, or a default that is exactly the next number of a sequence, counts as automatic numbering (decision 19) for `NUMBER(p)` and `NUMBER(*,0)`. For a plain `NUMBER` it doesn't, because such a column can hold other numbers than whole ones; the review says so as a loss. A trigger that numbers rows isn't recognised.
- Virtual and invisible columns are ordinary columns with their values. Not copied: `BFILE`, object types, nested tables. Temporary tables can't be copied; an external table can, with a remark. A security policy on the table is said as a loss, because it may hide rows or values.
- A table that somebody alters between the start and the last row stops the copy: "Someone changed the definition of the source's table during the copy. Try again."

### SQL Server as the target

- The rows go the way of Import CSV: as text into temporary tables while they come, then with one `INSERT … SELECT` in one transaction with the new table and its key. Until the last row has come, the target table is neither there nor locked. The temporary tables take about as much room in `tempdb` as the table itself.
- What a column takes is Import CSV's rule for it, and the review says it beforehand. A whole number, a decimal or a floating-point number goes into any number column that holds it exactly. A text goes into a number, date or `uniqueidentifier` column only when it is written exactly as such a value is (`7`, not `007`). A value of any type but bytes goes into a text column as its text. A floating-point `-0` becomes 0 in a whole number, decimal or money column, which the review says.
- A time with an offset goes into `datetime2`, `datetime` and `smalldatetime` as its time in UTC, which the review says as a loss.
- Never: bytes into text or text into bytes, anything into `json`, `hierarchyid`, `sql_variant`, spatial or encrypted columns, or into `xml` with a schema.
- Copy is also disabled for a target with an `INSTEAD OF` trigger, for one with a column that takes no NULL, has no default and gets no values, and for a new table of more than 1,024 columns. A row over SQL Server's 8,060 bytes (hundreds of filled columns) is refused only by the server, at the end; nothing is written then either.
- In a key SQL Server compares texts by the database's collation and without the blanks at the end, and bytes without the zeros at the end. The review says so.
- There is no time limit for another session's lock, as in a copy within SQL Server: Stop ends the wait.

### PostgreSQL as the target

- The rows go in with one `COPY` while they come, in one transaction with the new table and its key. An existing table can be read and written by others meanwhile, but not altered or dropped.
- PostgreSQL reads many texts generously: it rounds numbers and fractions of a second, cuts blanks and names, and takes `007`, `yes` or `now`. So every value is checked before it is sent. A whole number, a decimal or a floating-point number goes into any number column that holds it exactly. A text goes into a number, `boolean`, date, time or `uuid` column only when it is written exactly as such a value is (`7`, not `007`). A value of any type but bytes goes into a text column as its text. A floating-point `-0` becomes 0 in a whole number or `numeric` column, which the review says.
- A seventh digit of a second is cut, not rounded, where the column keeps six. A column that keeps fewer refuses a longer fraction.
- A text also goes into an enum, `json`, `jsonb`, `xml` and every other type, and PostgreSQL decides whether it can read it. For a type that isn't named here (`interval`, arrays, `inet`, …) the review says as a loss that PostgreSQL may write the value in another way.
- A time with an offset goes into `timestamptz` as its moment and into `timestamp` as its time in UTC; both are losses.
- Never: bytes into text or text into bytes, and anything into `money` or `"char"`.
- Copy is also disabled for a target whose row-level security applies to the user (`COPY` doesn't work there), for one with a column that takes no NULL, has no default and gets no values, for a new table of more than 1,600 columns, and for a new name that a type has. `COPY` ignores a table's rules, which the review says.
- The character U+0000 can't be stored. In a database that isn't in UTF-8 a character that its encoding lacks stops the copy; without an encoding (`SQL_ASCII`) lengths count in bytes.
- A sequence that numbers a column moves only ahead. When the user may not move it, or it counts down, the review says so.
- A row over PostgreSQL's 8,160 bytes (hundreds of filled columns; a long text counts with 18) is refused only by the server; nothing is written then either.
- There is no time limit for another session's lock: Stop ends the wait.

### MySQL and MariaDB as the target

- The rows go in with many-row `INSERT`s while they come. A new table is an InnoDB one in `utf8mb4` with the database's own collation, if that is one of `utf8mb4`. It is made with its key, filled under another name (`_mdbnavigator_…`) and renamed at the end, as in a copy within MySQL; so is what happens when it can't be removed. An existing table gets all rows in one transaction, and nobody can alter or drop it meanwhile.
- The schema is the database: both must have the same name.
- In strict mode too these servers change some values without a word: they round numbers and fractions of a second, cut the blanks at the end of a `char`, take an enum's member in other letters or by its number, and read the year 26 as 2026. So every value is checked before it is sent, and any warning of the server stops the copy. A whole number, a decimal or a floating-point number goes into any number column that holds it exactly, and into `bit` and `year`. A text goes into a number, date, time or `uuid` column only when it is written exactly as such a value is (`7`, not `007`), and into an enum or set only when it is one of its values, letter for letter. A value of any type but bytes goes into a text column as its text.
- `true` and `false` are 1 and 0. A floating-point `-0` becomes 0 in a whole number, `bit` or `decimal` column and in a `float(7,3)` or `double(10,3)`, and on MariaDB in every column. In a `float(7,3)` or `double(10,3)` the server rounds the stored number once more, so `-0.1` shows as `-0.100` but isn't equal to a `double` of `-0.1`; the review says so. `NaN` and the infinities stop the copy.
- A seventh digit of a second is cut, not rounded, where the column keeps six. A column that keeps fewer refuses a longer fraction.
- A time with an offset goes into `datetime` as its time in UTC and into `timestamp` as its moment; both are losses. A `timestamp` holds the years 1970 to 2038, on MariaDB from 11.5 on to 2106; other moments stop the copy. A time without an offset doesn't go into `timestamp`.
- MySQL's `json` keeps a value, not its text: the order of the names, blanks and repeated names are lost, and it reads a number with many digits as a double. The review says so as a loss. MariaDB's `json` keeps the text. Both have a limit of levels (100 on MySQL, 31 on MariaDB before 12.2).
- MariaDB's `uuid` takes no UUID with 8 to f as its 13th digit and 01 to 80 as its 17th and 18th. No version in use gives one, but SQL Server's `NEWSEQUENTIALID()` can; such a value stops the copy, and the review says so. MySQL has the UUIDs as `char(36)`.
- A character that an existing column's character set lacks (an emoji in `utf8mb3`) stops the copy. The server is asked about each character once, because it would put a `?` there.
- Never: bytes into text or text into bytes, and anything into the spatial types and `vector`. Into MariaDB's `inet4` and `inet6` a text goes, which MariaDB may write in another way; the review says so as a loss.
- Copy is also disabled for a target whose storage engine can't undo a copy (MyISAM, Aria, MEMORY), for one with a column that takes no NULL, has no default and gets no values, for a new table whose columns are too many (1,017, or fewer when they are wide), and for a name that ends with a blank, has an emoji or, for a table, is too long for the name of its file (51 letters like 漢).
- In a key both compare texts by the table's collation, where `a` and `A` are often the same, and some collations leave out the blanks at the end. The review says so.
- A row that is longer than the server's `max_allowed_packet` stops the copy, and the review names that size when rows can be so long.
- When the server refuses a row, the message names the row and mostly the column. For a duplicate key, a foreign key or a check it has the server's words only, which name the constraint. When the target has triggers, the row isn't named, because it can be one that a trigger wrote.
- Another session's lock on the table is waited for: 50 seconds at most, another transaction's lock on a row as long as the server's `innodb_lock_wait_timeout` says (50 seconds, as a rule), as in a copy within MySQL. A review waits 20 seconds.

### Oracle as the target

- The rows go in with `INSERT`s that the driver runs for many rows at once, as in a copy within Oracle. A new table is made with its key, filled under another name (`MDBNAVIGATOR_…`) and renamed at the end; so is what happens when it can't be removed. An existing table gets all rows in one transaction. The schema is the one that the connection has open.
- **An empty text is NULL in Oracle,** so it arrives as NULL, in a `CLOB` too: there it could be told from NULL, but not from every other empty text of the server. The same goes for an empty `RAW`; an empty `BLOB` stays one. Where the column takes no NULL, an empty text stops the copy.
- Oracle changes some values without a word: it rounds decimals and fractions of a second, and makes 15 October 1582 of the ten days before it, which its calendar leaves out. So every value is checked before it is sent. A whole number, a decimal or a floating-point number goes into any number column that holds it exactly, and a `BOOLEAN` takes 0 and 1. A text goes into a number, `BOOLEAN` or date column only when it is written exactly as such a value is (`7`, not `007`), into an interval as Oracle writes one, and into `JSON` when it is JSON. A value of any type but bytes goes into a text column as its text.
- A `VARCHAR2` holds at most 4,000 bytes, however many characters it is declared for, so a longer text stops the copy; the review says so from 1,001 characters on. `VARCHAR2(n BYTE)` columns of an existing table count bytes too. On a server whose character set isn't Unicode new text columns are `NVARCHAR2(n)` up to 2,000 and `NCLOB`, and a character that an existing column's set lacks stops the copy.
- `NaN` and the infinities go only into `BINARY_FLOAT` and `BINARY_DOUBLE`. A floating-point `-0` becomes 0.
- **JSON** is kept by its value: blanks go, and zeros that say nothing (`1.50` is `1.5`). A name that comes twice in an object stops the copy. Before 21 a single value (`5`, `"x"`) does too.
- A time with an offset keeps it in `TIMESTAMP WITH TIME ZONE`, from -12:59 to +14:00; Oracle's driver can't read others again. It goes into `DATE` and `TIMESTAMP` as its time in UTC and into `TIMESTAMP WITH LOCAL TIME ZONE` as its moment; both are losses. A time without an offset goes into neither type with a zone.
- **Numbering:** one column of a table, a whole number without NULL, becomes `GENERATED BY DEFAULT AS IDENTITY`, the primary key's first. Into an existing identity the numbers go too, and the next one moves past them; not into one that is `GENERATED ALWAYS`, which the review says, and when foreign keys point to it Copy is disabled.
- **No primary key** in the new table when one of its columns is a `CLOB`, `BLOB`, `JSON` or `TIMESTAMP WITH TIME ZONE`, when it has more than 32 columns, or when its values can take more than 6,398 bytes. The review says which.
- **Names stay as they are,** so most need double quotes in Oracle (`"id"`); the review says so. Copy is disabled for a name that is too long (128 bytes, 30 on old settings), with a double quote in it, for a column `ROWID`, and for a column with two hyphens in a row (`a--b`): Oracle's driver then doesn't find the values of the statement.
- Never: bytes into text or text into bytes, a UUID into `RAW`, and anything into `XMLTYPE`, `VECTOR`, `ROWID` and types of somebody's own. Copy is also disabled for a temporary or external table, a materialized view, a table that is switched to read-only, for one with a column that takes no NULL, has no default and gets no values, and for a new table of more than 1,000 columns.
- There is no time limit for another session's lock on a row: Stop ends the wait.

### SQLite as the target

- Only with `Sqlite:AllowWrites`. One transaction with the new table and its key; the file is locked when the source's first rows are there, and a source that then sends nothing for a minute ends the copy.
- **A new column** is `boolean` (1 and 0), `integer`, `decimal(p,s)` or `numeric`, `real`, `varchar(n)` or `text`, and `blob`. Dates, times, UUIDs and JSON are `text` in the shared form, which SQLite's date functions read: a column declared `date` would be one for numbers there. SQLite checks no limits, which the review says as a loss.
- **Numbers** are whole numbers of 64 bits or doubles. A decimal that a double can't give back digit by digit (from about 16 digits) stops the copy, and so does `NaN`; the infinities are kept. A floating-point `-0` becomes 0.
- **Numbering:** a whole number that is the whole key becomes `integer` with `AUTOINCREMENT` when the source numbers it. Any other numbered column becomes a plain number, a loss. The next number is the highest copied one plus one, at least 1.
- **An existing table** takes a value by the words of its column's type: into a number column a number, or a text written exactly as one; into `boolean` 0, 1, `true` and `false`; into `text` everything but bytes, as its text; into `blob` bytes only. A text that SQLite would turn into another number (`007`) stops the copy in a column that is one for numbers to SQLite. `NULL` stops it in a primary key, where SQLite would keep it. A whole-number column of a `STRICT` table takes nothing but whole numbers of 64 bits; the review says so when the source's type can have others.
- Foreign keys, checks, unique constraints and triggers of an existing table apply. An error of SQLite's names the row by its number.
- Texts are kept as they are, the character U+0000 included. In a file that keeps texts in UTF-16 too.

### Guests of the demo

- `POST tableCopy/review` is open to guests; `POST tableCopy` stays `403`.
- The tree offers Copy Table to Another Server…, and not Copy Table…, to a guest who is connected to servers of two types. The dialog ends at the review: no Copy button, a sentence that the demo's databases are read-only, and Open as script.
- The list of servers has only those of another type: a copy within one type has no review, so there is nothing a guest could see.
- The review doesn't look at the login's rights to write, so on the demo's read-only logins it is the same as for everyone. An existing table can be picked too; that review has no script, as for everyone.
- A review reads catalogs only, and counts as one request against the limits a guest already has.

## Contract changes

All are additive.

| Where | Change | Step |
|---|---|---|
| `Providers.Abstractions` | The shared types, the shared column and table, the text form of each type with its reader and writer (pure code) | 2.11a |
| `IDatabaseClient` | Two new parts: the reading half (`TransferReader`: describe a table, open it for reading) and the writing half (`TransferWriter`: review, write). A provider that doesn't declare the feature throws `FeatureNotAvailableException` | 2.11a |
| `DatabaseFeature`, `databaseFeature.ts` | New `CopyToOtherTypes`, `CopyFromOtherTypes` | 2.11a |
| `POST tableCopy` | Takes two connections of different types when both features are there. Otherwise the answer stays a failed copy; its message names the two types ("Copying a table from MySQL to PostgreSQL is not supported yet.") | 2.11d |
| `POST tableCopy/review` | New. The same body without `copyId`. `200` with the columns (source type, target type, remarks with their weight, which values can stop the copy), the table's remarks, what no new table gets, what blocks Copy, and the `CREATE TABLE` statement with the remarks as comments; also when something blocks Copy. `400` for two connections of one type, `404` for a table that isn't there | 2.11d |
| `TableCopyFinished.notes` | Carries the review's remarks for a copy across types. No new field | 2.11d |
| `tableCopyForm.ts` | `copyTargetConnections` offers other types by the two features | 2.11e |
| `POST tableCopy/review` | Open to demo guests | 2.11k |

Nothing changes in the app's own database, in the hub's messages or in the limits (`TableCopyLimits`).

## Testing

- **The shared values** get unit tests of their own, without a database: every form, its limits, and what is refused. A new project, `tests/MDBNavigator.Providers.Abstractions.Tests`.
- **Each provider's two translations** (its types to shared ones, shared ones to its types) are pure functions with unit tests in the provider's test project.
- **One table with every type per server** ("all types"), with the values that hurt: the smallest and largest, NULLs, empty texts, an emoji, a line break, the last digit of a second.
- **The round trip is the main API test:** copy the all-types table from A to B, then read both through their reading halves. The two must give the same shared values, except where the review announced a difference. It runs for all six directions. Until a target has its reading half, the test reads it with the server's own driver.
- **Refusals:** for each direction, the values that must stop the copy, and that nothing is left on the target.
- **Stop, a lost connection, all or nothing** are tested once per writing half; the machinery under them is already tested by 2.5, 2.8l and 2.10k.
- **Memory:** the API tests already start PostgreSQL, SQL Server, MySQL and MariaDB; the new tests use those containers. Only the copies from MySQL and MariaDB to SQL Server start a pair of their own (2.11h), because a test class can share the containers of one collection.
- **UI:** unit tests for the form's and the review's rules; the accessibility scan covers the new step.
- **Existing copy tests pass unchanged** after every step.

## Steps

Each step ends with a working app, green tests and its docs updated. One commit per step on `2.11-copy-across-types`.

| Step | Contents | Needs |
|---|---|---|
| **2.11a** Groundwork | The shared types and value forms with their tests; the two client parts and the two features, which no provider declares yet. No visible change. | – |
| **2.11b** PostgreSQL reads | PostgreSQL's reading half: columns as shared types, rows as shared values, in a snapshot. | a |
| **2.11c** SQL Server writes | SQL Server's writing half: what a shared table becomes, create or append, all or nothing. | a |
| **2.11d** Review and run | `POST tableCopy/review`; `POST tableCopy` across types in the Workbench. The first direction works through the API: PostgreSQL to SQL Server. | b, c |
| **2.11e** The dialog | Other types among the targets, the review step, Open as script, the remarks in the result. | d |
| **2.11f** SQL Server reads | Its reading half. | a |
| **2.11g** PostgreSQL writes | Its writing half. All four directions between the two. | a |
| **2.11h** MySQL and MariaDB read | Their reading half, on both servers. | a |
| **2.11i** MySQL and MariaDB write | Their writing half, on both servers. All six directions. | a |
| **2.11j** Automatic numbering | Decision 19, in all three writing halves. | g, i |
| **2.11k** Demo and docs | Guests get the review and the script. README, the roadmap, the start page's text. | all |

Steps b, c, f, g, h and i need only a, so their order can change if one turns out harder than thought.

## How the steps are built

As in 2.8 ([how](sql-server.md#how-the-steps-are-built)): an Opus agent writes the plan, a second agent reviews it, a Sonnet agent writes the code, an agent runs the checks, a fresh agent reviews the code, and the step is committed on `2.11-copy-across-types`.

A step stops and waits for the owner when:

- a question touches decisions 1–5;
- a check still fails after two rounds of fixes;
- a test of the copy within one type, or of Import CSV, would have to change;
- the step is 2.11k.

Docker must run on the owner's machine: every step from 2.11b on tests against real servers.

## Risks

| Risk | What we do |
|---|---|
| A value changes on the way and nobody notices. | The round-trip tests compare every type in all six directions; a writing half refuses what its column can't hold exactly, by the rules Import CSV already has. |
| Text in the middle makes big tables slow. | Measured in every writing step (decision 21). If it is too slow, a shared type can get a faster form later without changing the halves' contract. |
| The target compares texts differently (case, accents, blanks at the end), so a primary key that was unique no longer is. | The copy fails with the target's own error and writes nothing; the review warns of it for text keys (decision 18). |
| A type's text form differs between versions of a server. | The all-types tables run on the versions the project supports; a type that goes "as text" is a text on the target, so nothing has to read it back. |
| The review and the copy disagree, because the table changed in between. | The copy never uses the review (decision 11); its result carries its own remarks. |
| The reading and writing halves duplicate the copy within one type. | The writing halves reuse its code and Import CSV's (decision 13). The reading halves are new, and small: a catalog query and one `SELECT`. |
| Six directions make the API tests slower. | One all-types table per server, and the existing containers. |

## Known limits

What the steps found out about this feature and left as it is. In brackets the step whose plan says more.

- **A waiting source on SQL Server.** In a database with thousands of tables, reading a table's definition waits for another session's uncommitted `CREATE TABLE` or `ALTER TABLE`, also of another table. After 30 seconds the review or the copy ends with the server's timeout. (2.11j)
- **A waiting review.** The same happens when another session is just changing the table in question, on any server: the review answers with the server's error after at most 30 seconds. (2.11d)
- **A waiting copy.** Into SQL Server and PostgreSQL there is no time limit for another session's lock. The copy keeps its place among the user's running queries until the lock is gone or Stop is pressed. (2.11c, 2.11g)
- **Others wait behind a MySQL or MariaDB source.** While a copy reads a table there, an `ALTER TABLE` of another session waits, and every reader that comes after the `ALTER TABLE` waits with it. (2.11h)
- **A table can stay behind on MySQL and MariaDB** under its temporary name (`_mdbnavigator_…`) when the server can't be reached at the moment the copy fails. The message names it. (2.11i)
- **The first rows from PostgreSQL** must arrive within 30 seconds after the copy asks for them. A row-level security policy that is slow for every row can take longer; then the copy ends and says so. (2.11b)
- **After Stop, a server that doesn't answer** costs one connection until the network gives up. (2.11f, 2.11h)
- **A row that is too big for the server** (SQL Server 8,060 bytes, PostgreSQL 8,160, InnoDB's old row formats) is refused only by the server, late in the copy. Nothing is written then. (2.11c, 2.11g, 2.11i)
- **A database trigger of SQL Server that commits while the key is added:** the message says that the table may be there without its rows, although it has them. (2.11c)
- **`char(n)` of SQL Server made with `ANSI_PADDING OFF`** isn't filled up with blanks, although the review says so. Read in the manual, not tried. (2.11c)
- **MariaDB's `enum` with `CHARACTER SET binary`** and a member that isn't plain ASCII is refused, although MariaDB would store it. (2.11h)
- **MySQL's `sql_generate_invisible_primary_key`** gives a new table without a key a hidden column that the review doesn't mention. (2.11i)
- **SQL Server's `json` and `vector` columns** (2025) are recognised by name; no test runs on that version. (2.11f)
- **A login that may only `SELECT` on a SQL Server source** doesn't see the defaults, so a column that a sequence numbers isn't recognised as numbered. (2.11f)
- **A half of an emoji in a SQLite file in UTF-16** that stands before another character is read by SQLite as one other character, without an error. Only a program with a fault writes such a text. (2.13k)
- **A whole number of 64 bits comes back from Oracle as a decimal.** It becomes a `NUMBER(19)`, which also holds numbers beyond 64 bits. So a `bigint` of PostgreSQL or an `integer` of SQLite that numbers itself doesn't after it went to Oracle and back; the review says so. (2.21l)
- **Redacted values of Oracle** (Data Redaction) arrive as the login sees them. For texts the hash shows that they aren't what is stored, and the copy stops; for numbers and dates nothing shows it. (2.21l)
- **A `LONG` or `LONG RAW` beside a `CLOB`, `BLOB` or `JSON`** in one existing table of Oracle: a row with more than 4,000 bytes in both is refused by the server (`ORA-22295`). (2.21l)
- **Oracle before 21** refuses JSON that is a single value, by its manual; no test runs on such a version. (2.21l)
- **When the session ends while the dialog is open,** or the account page is opened, the form starts afresh. The message of a failed review can then stand over a form for a copy within one type, and a result shows each remark in a box of its own. (2.11e)

### Found in existing features, not changed

Faults that the steps found in the copy within one type, in Import CSV and in Edit Data. They were there before and were left alone, because no test of these features may change here. They are the owner's to decide.

- **Copy within PostgreSQL:** the snapshot begins before the table is locked, so a change of the table between the two isn't noticed. (2.11b)
- **Copy within PostgreSQL:** the read doesn't hear Stop; only the write does. (2.11b)
- **Copy within PostgreSQL:** the columns that a primary key only `INCLUDE`s become part of the new table's key. (2.11b)
- **Copy within PostgreSQL and Import CSV:** moving the sequence at the end can move it back, and fails when all numbers are negative. (2.11g)
- **Copy within SQL Server:** a login that may see the table's definition but not its row-level security policy copies fewer rows, and the result doesn't say so. (2.11f)
- **Server activity on Azure SQL Database:** `SqlServerActivityReader` gives `DB_NAME()` to `HAS_PERMS_BY_NAME` without quoting it, so with a dot or a bracket in the database's name the permission seems to be missing. (2.11f)
- **Copy within MySQL and MariaDB:** a server that stops answering keeps the copy's session until the network gives up. (2.11h)
- **Copy within MySQL and MariaDB, and Import CSV:** a table name that is too long for the name of its file (51 letters like 漢) is refused only after all rows were sent. (2.11i)
- **Import CSV on MySQL and MariaDB:** `A` is stored as `a` in an `enum('a','A')`. (2.11i)
- **Import CSV on MySQL and MariaDB:** `-0.1` in a `double(10,3)` is stored as `-0.09999999999999998`. (2.11i)
- **Copy within SQL Server, and Import CSV there:** when a sequence numbers a column, rows that bring their own numbers don't move the sequence, and nothing says so. Read in the code, not tried. (2.11j)
- **Edit Data and Import CSV on SQL Server:** in a small database (up to about 150 tables) opening a table waits for another session's uncommitted `CREATE TABLE`. (2.11j)
- **Two test classes of MySQL** (`MySqlTableCopyTests`, `MySqlCsvImportTests`) change a static time limit while the same tests run against MariaDB. Seen in the code; it has not failed yet. (2.11i)

## Later

- Choosing a column's target type in the review.
- Plain indexes, unique constraints and foreign keys to tables that are already on the target.
- Defaults that are plain constants.
- MongoDB (2.16) as new halves. SQLite's came with 2.13k.

The website shows this list and the main types (`website/src/movingData.ts`): change both.

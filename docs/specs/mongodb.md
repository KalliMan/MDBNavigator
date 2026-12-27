# MongoDB support

What MDBNavigator does with MongoDB, and how the work is cut into steps. This covers roadmap step **2.15** (2.15a–2.15h, and 2.15r and 2.15s for fixes). Each step gets its own plan in `docs/plans/2.15x-*.md`, written just before it is built; this spec is what every plan must agree with. A plan that needs to change something here says so in its Decisions section, and the spec is changed in the same step.

Status: written 2026-12-26. Decisions 1–5 are the owner's, of the same day. The rest is the planner's proposal, which the owner reviews with this spec; a change goes into the steps that follow. Built: 2.15a (connect and tree), 2.15b (the reader of commands), 2.15c (reading), 2.15r (fixes after a review of 2.15a), 2.15d (writing), 2.15e (errors, messages, the editor's language), 2.15f (scripts from the tree), 2.15g (autocomplete and the assistant), 2.15h (the sample, the demo, the docs), 2.15s (fixes after a review of 2.15c–g). With that 2.15 is complete; what is left is under [Later](#later).

**How sure the facts are.** What 2.15a needed was tried on 2026-12-26 on MongoDB 8.0 and FerretDB 2.7 (`docs/plans/2.15a-connect-tree.md`, "What was observed") and corrected here. What mongosh 2.14 makes of the literals and methods was tried for 2.15b (`docs/plans/2.15b-parser.md`), and what the servers do with cursors, time limits, Stop, collations and `explain` for 2.15c (`docs/plans/2.15c-reading.md`). What a server can do to the app that isn't a real one was tried for 2.15r with a fake one (`docs/plans/2.15r-review-fixes.md`). What both servers do with every writing command, in the middle of an error, a time limit and a Stop too, was tried for 2.15d (`docs/plans/2.15d-writing.md`). Which errors both servers give, and with which words, was tried for 2.15e (`docs/plans/2.15e-errors-editor.md`). How long both take to sample every collection was tried for 2.15g (`docs/plans/2.15g-autocomplete-assistant.md`), and what FerretDB does when its PostgreSQL user can't write, how long its commands can run and what memory it takes for 2.15h (`docs/plans/2.15h-sample-demo-docs.md`). The rest was not tried yet: those facts come from MongoDB's and FerretDB's documentation as the planner remembers it. A point marked **(check)** is one the plan of its step must try before it decides, and it corrects this spec if needed. The driver's and FerretDB's current versions, image names and licences are such points: look them up, don't trust this text.

- [Goals](#goals) and [non-goals](#non-goals)
- [Decisions](#decisions)
- [The query language](#the-query-language)
- [Behaviour by feature](#behaviour-by-feature)
- [Contract changes](#contract-changes)
- [Testing](#testing)
- [Steps](#steps)
- [How the steps are built](#how-the-steps-are-built)
- [Risks](#risks)
- [Later](#later)

## Goals

- **Connect to a MongoDB server, browse it, and read and change documents from the editor,** with the workspace people already know: the tree, query tabs, streamed results in the grid, Stop, the run limits, history, saved queries, saved connections.
- **The commands are the ones MongoDB users type every day** (`db.films.find({ year: 2006 }).sort({ title: 1 })`), not a format of our own.
- **Nothing a user types is run as a program.** The command text is read by a parser of our own and turned into driver calls; no JavaScript is evaluated, in the app or (as far as the app can prevent it) in the server.
- **The connection guard holds:** the app talks only to the address it checked, never to other members that a server names. (One exception is left, in decision 9.)
- **PostgreSQL, SQL Server, MySQL and SQLite behaviour does not change.** Their tests pass unchanged after every step.
- **FerretDB works too,** and is what the Compose sample and the public demo run.

## Non-goals

- A JavaScript shell: variables, loops, functions, `forEach`, `print`, `load`.
- `mongodb+srv` addresses, replica set discovery, sharded cluster administration, read preferences, transactions over several statements.
- Sign-in other than user name and password (no X.509, LDAP, Kerberos, AWS, OIDC).
- The ER diagram (documents have no foreign keys), server activity, Edit Data, Import CSV and Copy Table for MongoDB in this step. Copy between SQL and MongoDB is roadmap step 2.16.
- GridFS, change streams, time series and capped collection options, schema validation rules, users and roles.

## Decisions

### The owner's

All of 2026-12-26.

1. **MongoDB is supported for real:** the automated tests and CI run against the real MongoDB server.
2. **The public demo and the Compose sample use FerretDB,** and the docs say so. MongoDB's server image (SSPL, not an open-source licence) is used **for tests and CI only**, never in Compose, the demo or the app's image. This is a new exception to the licence rule, written into CLAUDE.md in 2.15a. FerretDB itself is Apache-2.0; the PostgreSQL image it needs also contains PostGIS (GPL), so that image is used as MySQL's and MariaDB's are: only as a server next to the app.
3. **Reading and writing from the editor** in this step: `insertOne`, `updateMany`, `deleteMany` and the like, next to `find` and `aggregate`. Editing documents in a grid comes later.
4. **Built by agents, committed on a branch.** Each finished step is committed on `2.15-mongodb`, one commit per step, never on `master` and never pushed. The owner reviews and merges.
5. **Built straight after 2.17 and 1.13,** on a branch that starts from theirs.

### The planner's

6. **The existing provider contract, not a second one.** A MongoDB provider implements `IDatabaseProvider` and `IDatabaseClient` as the others do: collections are what `ISchemaReader` calls tables, a command text is a script for `IQueryRunner`, documents come back as rows. The parts MongoDB doesn't get in this step throw `FeatureNotAvailableException`, and their features are not declared, as SQLite does for server activity. Why: the tree, the tabs, the grid, the hub, Stop, the limits, history and saved queries then work without a second path through the app, and 2.16 can reuse the shared types of 2.11. This replaces the roadmap's sentence that MongoDB "needs a provider contract of its own": where the contract really is too narrow (a result whose columns grow, below), it is widened for everyone, additively.

7. **One `ServerType`, `MongoDB`,** with the API name `MongoDB`. A new project `MDBNavigator.Providers.MongoDb`, referencing only `Providers.Abstractions`, in folders like the other providers (`Provider`, `Schema`, `Queries`, `Shell` for the parser).

8. **Driver: `MongoDB.Driver` (Apache-2.0)**, 3.14.2. It brings MongoDB.Bson and DnsClient (Apache-2.0), SharpCompress, ZstdSharp.Port and Microsoft.Extensions.Logging.Abstractions (MIT) and Snappier (BSD-3-Clause). FerretDB speaks the same protocol, so one provider serves both, as one provider serves MySQL and MariaDB. The client tells which it is from the server's answer to `buildInfo`, where only FerretDB has a part named `ferretdb` with its version (its `version` is that of the MongoDB it stands in for), and names itself "MongoDB 8.0" or "FerretDB 2.7" (`ProductName`).

9. **A direct connection to one address.** The driver gets the IP address the guard checked and `DirectConnection = true`, so it never follows the member list of a replica set to hosts nobody checked (tried with a replica set of one that names another address: no connection went there; it is an automated test). The host name is used only to check the certificate. Consequences, documented: one server per connection; a write sent to a secondary fails with the server's "not primary"; reads are sent with the read preference `primaryPreferred`, or a secondary would refuse them too; no `mongodb+srv`; no service that picks the server by its name in the TLS handshake (MongoDB Atlas), because the driver only knows the address. The exception: when a certificate names an address for its issuer's certificate and the server didn't send that one, .NET fetches it in the driver's handshake. The app's own handshake before it doesn't, but the driver has no setting for this (its `SslSettings` has no chain policy).

   **MongoDB is refused in the guard's `Public` mode,** as MS SQL Server is, also when an `Allow` entry covers the host. (2.15a had allowed it; a review then showed what a hostile server can do to the app: see Risks.) `AllowList` and `Off` allow it: a listed server is a trusted one.

10. **Sign-in: a user name and password (SCRAM), or neither** for a server without access control, which is how MongoDB installs by default. The connect dialog's Database field is, as in a MongoDB address (`mongodb://user@host/db`), both the database opened first and the database the user is looked up in; empty means `admin` for the sign-in and no database opened first. (FerretDB looks a user up by the name alone.) No new field and no change to saved connections' columns. The validators and the `SavedConnection` entity allow an empty user name for MongoDB only (then the password must be empty too).

11. **Encryption as PostgreSQL's choices** (2.9): `prefer` (the default), `require` (encrypted, certificate not checked) and `verify-full` (checked against the host name, private authorities from the folder of 2.9); no `disable`, as for the others. MongoDB has no upgrade inside the connection, so for `prefer` the app makes a short TLS handshake of its own first, and tells the driver to connect with or without TLS by its result. The password isn't sent in clear text either way: SCRAM never sends it.

12. **The commands are mongosh's syntax, read by our own parser.** See [The query language](#the-query-language). Why not JSON command documents (`{ "find": "films", … }`): nobody types those. Why not a JavaScript engine: it would run a stranger's program inside the app.

13. **Server-side JavaScript is refused by the app:** `$where`, `$function`, `$accumulator`, `$code` and every key that begins with `$_internal` (`$_internalJsEmit` runs JavaScript too), at any depth of any argument and however the key is written (`"\u0024where"`), and `mapReduce`, `eval` and `Code(…)`. They run a program in the database server that Stop and the limits don't reach.

14. **A result set is one command's documents, flattened one level.** Each top-level field is a column, in the order the fields first appear (a server puts `_id` first by itself). Nested documents and arrays are cells of the category `Json`. The columns of the first batch come from its documents; when a later document has a field that is new, or a value of another type than its column had so far, the batch that brings it carries the whole column list again, and the grid adds new columns at the right. At most 1,000 columns; the fields after them stand together as one document in a last column `(more fields)`. This is the one widening of the stream contract (`QueryBatch.Columns` on a later batch), and it is additive: the other providers never send it. A field that a document doesn't have is shown as `NULL`, like a field that is null (a known limit of the table form; `$exists` tells them apart).

15. **Values as the grid's cell forms** (`MongoCellValue.cs` ↔ `cellValue.ts`, added to the list in CLAUDE.md): numbers as numbers where a double holds them, `Long` beyond 2^53 and `Decimal128` as strings, `ObjectId` as its 24 hexadecimal characters, dates as ISO 8601 text in UTC, always with milliseconds (so that they sort as text), binary as `0x` hex and a UUID as such, a nested document or array as JSON text whose inner values use MongoDB's relaxed Extended JSON (`{ "$oid": … }`); the reader of commands takes that text back. A column's `DataTypeName` is the BSON type of its values so far (`objectId`, `string`, `int`, `long`, `double`, `decimal`, `bool`, `date`, `document`, `array`, …) or `mixed`; its category is what they have in common. The forms are listed in `docs/api.md`.

16. **What the app waits for and keeps has an end of its own,** whatever the server does (2.15r): 15 seconds for the first commands of a connect, 30 for a request of the tree, 30 more than its time limit for a command; 100,000 entries and 16 MB for a list, 100 documents and 8 MB for a sample, 1 MB for a short answer, 1,000 characters for a name, 1,000 answers in a row without a document. A command without any time limit goes on as long as the server answers the driver's sign of life. **Limits and Stop are as for the other types:** the row limit per result set, the bytes per row (longer values cut), `MaxRunSeconds` as the command's `maxTimeMS` (and a second more) and as the app's own timeout. Stop cancels the driver's call, which closes its connection. MongoDB then ends an operation that reads (within 0.7 s when tried), but not one that writes: an `updateMany` went on to its last document 20 s after its client had gone. So each write runs in a session of its own, and the app ends it with `killSessions` when it stops waiting; a user may always end their own. FerretDB 2.7 ends nothing: it has no `killOp`, its `killSessions` does nothing, and only `maxTimeMS` ends the work, which each `getMore` needs again. So on FerretDB every command has a `maxTimeMS`, 10 minutes when nothing else limits it. A write that was stopped, ran out of time or lost its connection ends as `ChangesKeptException`, as in MySQL's provider, with a message that says what may be in the database: on MongoDB nothing, a part or everything of an `updateMany`, `deleteMany`, `insertMany` or `$merge`; on FerretDB, where a command is one transaction of PostgreSQL's, nothing or everything, and perhaps later.

17. **Demo guests can't write, and the app says so before the server does.** The parser knows which commands write (and `$out` and `$merge` in a pipeline, at any depth, also with `explain`); for a guest the whole script is refused before anything is sent: a failed run (the text is read in the run, not in the request, so it is no 403) that counts as a refused action. How the provider knows: `ConnectionSettings.IsReadOnly`, set in `ConnectionOpener` for every connection of a guest, own servers included. A request that nobody can be found for counts as a guest's. Nothing else sets it yet; a "read only" box for users could. The sample's FerretDB user can't be read-only: FerretDB 2.7 gives every user the right to read and write everything, whatever roles are asked for. But it runs all commands as the one PostgreSQL user it connects with, and that one can be: in the demo it may only read, and its transactions are read-only (2.15h). So the server refuses a guest's write as well, also one that doesn't come through the app.

18. **Each feature is declared in the step that builds it.** After this step MongoDB declares `RunQueries`, `Scripts`, `Autocomplete` and `Assistant`; not `Diagram`, `Plan`, `ServerActivity`, `CancelQuery`, `EditData`, `CopyTable`, `ImportCsv`, `CopyToOtherTypes`, `CopyFromOtherTypes`.

19. **Tested versions:** MongoDB 8.0 (images `mongo:8.0`) and FerretDB 2.7.0 (`ghcr.io/ferretdb/ferretdb:2.7.0` with `ghcr.io/ferretdb/postgres-documentdb:17-0.107.0-ferretdb-2.7.0`). Others may work and are not tested, and the README says so.

## The query language

One command per statement. A statement ends at a `;` outside brackets and strings, or at a line end where every bracket is closed, unless the next line starts with a `.`, a `(` or a `[`, or this one ends with a `.` (so a chain can go over several lines, with comments and empty lines between them; JavaScript has the same rule). Comments: `//` to the line end and `/* … */`.

The whole text is read before anything of it runs: a mistake in the last command means that none is sent. MongoDB has no transaction here that would take back what the first ones wrote. Limits: 1,000,000 characters, 10,000 commands, 90 brackets inside each other (the driver sends at most 100 levels).

```
db.<collection>.<method>(<arguments>)[.<modifier>(<arguments>)]…
db.getCollection("<name>").<method>(…)        // names that are not plain words
db["<name>"].<method>(…)                      // the same
db.<method>(<arguments>)                        // the database's own methods
```

A name with dots is one collection (`db.system.profile.find()`). An empty name and one with a `$` are refused, as MongoDB and mongosh do.

**Reading:** `find(filter?, projection?)`, `findOne(filter?, projection?)`, `aggregate(pipeline, options?)` (or the stages as arguments of their own), `countDocuments(filter?)`, `estimatedDocumentCount()`, `count(filter?)` (deprecated in mongosh, still typed: without a filter the estimate), `distinct(field, filter?)`, `getIndexes()`; on the database: `getCollectionNames()`, `getCollectionInfos()`, `stats()`.
Modifiers of `find`: `sort`, `limit`, `skip`, `projection`, `hint`, `collation`, `maxTimeMS`, and `count()`, which counts with the `limit` and `skip` before it, as mongosh does. After `find` and `aggregate`: `explain(verbosity?)`, which returns the plan as one document (the plan viewer comes later), and `pretty()` and `toArray()`, which are typed out of habit and change nothing here. Nothing can follow `count`, `explain` and `toArray`, nor any other method.

**Writing:** `insertOne(doc)`, `insertMany(docs, options?)`, `updateOne(filter, update, options?)`, `updateMany(…)`, `replaceOne(filter, doc, options?)`, `deleteOne(filter)`, `deleteMany(filter)`, `findOneAndUpdate`, `findOneAndReplace`, `findOneAndDelete`, `createIndex(keys, options?)`, `dropIndex(name or keys)`, `drop()`, `renameCollection(newName)`; on the database: `createCollection(name, options?)`, `createView(name, source, pipeline)` (on FerretDB 2.7 the app refuses it: the server says ok and makes an ordinary collection). The filter of a delete is a must, and an update without operators is refused, as in mongosh. So is one that changes nothing (`[]`, `{ $set: {} }`), unless it may insert (`upsert`), and two of `returnDocument`, `returnNewDocument` and `returnOriginal` together. An unknown option is an error, where mongosh drops it without a word. `createCollection` takes only `collation` (the rest is a non-goal). A write answers with one row: what the driver reports (`insertedId`, `matchedCount`, `modifiedCount`, `deletedCount`, `upsertedId`, …; the table is in `docs/api.md`), and its count is the statement's "documents affected".

**Not there, with a message that says what to do instead:** `use <db>` (the query bar chooses the database), `show …`, `db.runCommand`, `db.adminCommand`, `db.getSiblingDB`, `dropDatabase`, `mapReduce`, `bulkWrite`, `watch` and the stage `$changeStream` (it never ends), the methods for users, roles and the server's administration, the old `insert`, `update`, `remove`, `save` and `ensureIndex`, `forEach` and `map`, variables and anything else that is JavaScript. An unknown method names the nearest known one, or lists those there are.

What counts as a refused action for a demo guest: server-side JavaScript, `runCommand`, `adminCommand`, `getSiblingDB`, `getMongo`, `dropDatabase`, `rs`, `sh` and the administration. The others are only mistakes.

**Arguments** are MongoDB's shell literals, read as data, never run: documents with quoted or plain keys, arrays, strings in `"…"` or `'…'`, numbers, `true`, `false`, `null`, regular expressions `/…/flags`, and the constructors `ObjectId("…")`, `ObjectId()` (a new one), `ISODate("…")`, `new Date("…")`, `new Date()` (now), `NumberLong(…)`, `NumberInt(…)`, `NumberDecimal("…")`, `UUID("…")`, `BinData(sub, "base64")`, `Timestamp(t, i)`, `MinKey()`, `MaxKey()`, and further `Double(…)`, `RegExp("…", "flags")`, `UUID()` (a new one) and the names mongosh prints its results with: `Long`, `Int32`, `Decimal128`, `Timestamp({ t: …, i: … })`. Strict Extended JSON (`{ "$oid": "…" }`, version 2) is read as what it means; mongosh would take it for a document. A trailing comma is allowed. Anything else (`undefined`, an operator, a function call, a template string, an identifier as a value) is an error with its place.

**Numbers** become what mongosh makes of them: a whole number of 32 bits an int (`1.0` and `1e3` too), every other one a double; `5n` is a long.

**Where we differ from mongosh, on purpose:** it changes or drops these without a word, and a `deleteMany` could then hit other documents.

| Text | mongosh 2.14 | Here |
|---|---|---|
| `9007199254740993`, a whole number no double holds | the double next to it | a long, or an error when it is too large for one |
| `{ year: 1, year: 2 }` | the last one | an error |
| `NumberLong("abc")`, `BinData(0, "***")`, `UUID("x")`, `new Date("abc")`, `ISODate("2020-02-30")` | 0, nothing, nothing, 1970, March 1 | an error |
| `new Date("2026-01-31T10:00:00")`, without a time zone | the time zone of the computer | UTC |
| `new Date("Jan 2 2020")`, `new Date(2020, 0, 2)` | read | an error that shows the form of a date |
| `/a/s` | the `s` is dropped | the `s` is sent |
| `010` | 8 | an error |
| `{ b: 1, 10: 2 }` | `10` moves to the front | the order as written |
| `"\ud800"`, half a character | another character | an error |

A parse error never reaches the server. It has a place, which the Error tab marks as it marks a SQL error's: a 0-based index into the whole text, of which the browser makes the line and column, as for the other types. For a bracket, text or comment that isn't closed, the place is where it opens.

## Behaviour by feature

Where nothing is said, MongoDB behaves as PostgreSQL does in `docs/api.md`.

### Connect and tree (2.15a)

- **Connect dialog:** a fifth entry, "MongoDB", port 27017, user name and password optional, the Database field explained ("also where the user is looked up; empty: admin"), encryption as decision 11. Saved connections and remembered passwords work as for the others.
- **Databases:** `listDatabases` by name, `admin`, `config` and `local` last. A MongoDB user without the right to list them all gets those they have some right in; when that gives none, the Database field's database alone.
- **Tree:** under a database, **Collections** and **Views** (the words come from the dialect: `sqlDialect.ts` gets the names of a server type's objects). No Procedures or Functions folders. No schemas (`hasSchemas: false`).
- **A collection's node:** **Fields (sampled)**: the top-level fields of the newest 100 documents with their BSON type, `mixed` where they differ, and how many of the sample have each; and **Indexes** with their keys and options. The newest come in natural order from the end: MongoDB reads only those of a collection, and where it has to sort for longer than 10 seconds the first 100 are taken instead. FerretDB would read the whole collection for them (6 to 9 s for the million of the sample, 10 s for thirty requests at once), so there it is always the first 100 (5 to 50 ms, thirty at once 0.04 s), even if newer documents have other fields. A view shows its source and pipeline. FerretDB 2.7 has no views: `createView` makes an ordinary, empty collection there.
- `system.` collections come last. `system.views` isn't listed (2.15h): it holds the definitions of the views, which the Views folder shows, and a collection's menu makes no sense there. It can still be read by its name.

### Running commands (2.15b parser, 2.15c reading, 2.15d writing)

- Decisions 12 to 17 and [The query language](#the-query-language).
- **Several result sets,** one per statement that returns documents; a write gives one row. A count is a row too, with the column `count`.
- FerretDB 2.7 drops a `collation` without a word in every command that reads. The app says so with a notice. In an update, a delete, `findOneAnd…` and `createIndex` FerretDB refuses it itself. In `$out`, `$merge` and `createCollection` it drops it too, and the app refuses those there. The same for an explained `$out` or `$merge`: FerretDB empties or makes the collection, with every verbosity. MongoDB 8.0 writes nothing then, so there it is sent; for a guest it is a write on both.
- A stopped read keeps its place among the user's running queries until FerretDB has ended it (2.15t).
- A `find` without `limit` streams until the row limit, in batches as the others do.
- `findOne` is a `find` with `limit(1)`.
- The reader's result is a `MongoScript` of `MongoCommand`s (`docs/plans/2.15b-parser.md`, "Contracts"); the steps that run them never look at the text again.
- The tab's database is the query bar's; `db` always means it.
- After `createCollection`, `drop`, `renameCollection`, `createView`, `createIndex` and `dropIndex`, and after a write that made a new collection, the tree and the completion cache are refreshed. The server says what may have changed (`changedObjects`), because a name in the text tells the browser too little. (After DDL elsewhere only the completion cache is.) The sampled fields are not read again after a write; Refresh does that. What `$out` writes into another database is not reported.

### Errors, messages, editor (2.15e)

- **Errors:** the server's message with its code name (`not authorized … (Unauthorized)`; an error about one document of a write has none: `E11000 duplicate key error …`), without the words that only say where in the server it arose. A line `HINT:` where the app knows what to do: "not primary", a mistyped operator or stage (the nearest known one), a sort that needs the disk, a document that is too large, a text or place index that is missing, a `$geoNear` that isn't first, duplicates in the way of a unique index (with a command that lists them), a new name that is taken, a cursor that is gone, what FerretDB does otherwise. A line `DETAIL:` with the broken rules of a failed validation; it holds the document's values, so "Suggest a fix" leaves it out. What the app itself refuses (server-side JavaScript, a guest's write, …) says so in its own text. No place for a server error (MongoDB gives none); a parse error has one.
- **Messages:** what the other types say: "3 rows", the time, notices; and for a write "documents affected". The history says it in the same words. A read that found nothing says when its collection isn't there (2.15g): neither server does.
- **Which errors are refusals** (for the demo's count): `Unauthorized` (13), a command the app refuses, a guest's write, a limit that ended a run (the app's own, and the server's `50`). Not `AuthenticationFailed` (18): a failed connect is counted already.
- **Editor:** a language of our own, `mongodb`: `db`, the method names, the `$` operators, the constructors, strings, numbers, regular expressions, comments. Only known names have a colour, and only in their place, so a typing mistake shows. The lists are in `mongoWords.ts` and in the provider, and a test compares them. The query bar's Explain buttons are not shown.
- **History and saved queries** keep the command text as they keep SQL. Neither keeps the server type: a saved query opens on the tree's database, whatever that is, as SQL of another type does.

### Scripts from the tree (2.15f)

- The menus, in the words of the SQL types' menus ("Script" for a text that only opens; "…" would mean a dialog). The first three entries of a collection or a view run at once, the others never by themselves:

| Node | Entries |
|---|---|
| Database | New Query for this database |
| Collections | Create New Collection, New Query for this database, Refresh |
| Collection | Find First 100 Documents, Find All Documents (the row limit applies), Count Documents; Create, Drop and Rename Collection Script; Insert Document Script, Create New Index; Refresh (the fields and indexes) |
| Index | Create Index Script, Drop Index Script |
| Views | Create New View, Refresh |
| View | Find First 100 Documents, Find All Documents, Count Documents; Query Definition, Drop View Script |

- The texts are made on the server, as for the SQL types ([Generated scripts](../api.md#generated-scripts)), and each is read by the reader of commands before it goes out. One that can't run here is a comment with the reason.
- There is no template to update or delete documents: the SQL types have none either.
- Names that are not plain words are written with `db.getCollection("…")`. So are names that are methods in mongosh (`stats`), because the texts are taken along to it.
- Guests get the same menus, as with the SQL types. Running a script that writes is refused (decision 17).

### Autocomplete and the assistant (2.15g)

- After `db.`: the collections and views, and the database's methods. After `db.<collection>.`: the methods. In a filter, projection, sort, update or index: the collection's sampled fields with their paths (`studio.address.city`), and the operators and options that fit the place. In a pipeline: the stages, and behind them the fields that the stages before leave. Each entry says what kind of thing it is, and a field its type.
- Nothing is offered in a comment, a regular expression, or a text that is a value. In quotes the list opens only where the text is a key, a field's name or `"$path"`, a collection, or one of a few fixed words (`"after"`, `"2dsphere"`): these are names that JavaScript wants in quotes, not texts. A path typed without its quotes gets them.
- The list opens after `.`, `$`, a quote, and a space where a key begins; not after `{`, where Enter makes a new line.
- One request per database fills the same browser cache as for the others; the sampled fields come with it, for at most 200 collections. They are from the newest documents, as in the tree; on FerretDB, for views and time series from the first ones, because the newest take a sort of everything there (8 s for 310,000 documents when tried, against 2 to 110 ms). The tree and the insert script ask FerretDB for the first ones too. At most 8 samples are read at a time over one shared client: with 20 users asking at once on MongoDB another one's list of collections took 5.7 s without that limit and 0.04 s with it, and one or two users got their names no later. The limits are in `docs/api.md` (`completion`). Refresh on a collection, on Collections and on Views clears the cache too, for every server type.
- **The assistant** is told the product and its version, that the answer must be commands, and every method, option and way to write a value that the reader knows; that text is made from the reader's own lists, so it can't promise more than there is. Only collection and field names and BSON types go out, as only table and column names do elsewhere, and no field name that looks like a value ([security](../security.md#ai-assistant)).
- **Its answer is read before it is shown,** because a model knows the whole of mongosh and uses it: when the reader, a read-only connection or FerretDB would refuse it, the dialog says why, under the answer. The user can still take it, or ask again. The app doesn't ask a second time by itself, because each request counts against a day's allowance.

### Sample database, demo and docs (2.15h)

- **Compose:** `--profile ferretdb` adds FerretDB with its PostgreSQL (the two images of decision 19; about 160 MB of memory together, 2.9 GB of images and 0.6 GB of data).
  - `sakila`: `films` (with their actors and categories inside), `customers` (with their address), `rentals` (with references to both, and their payments) and `stores` (with their staff). Four collections and not the 16 tables again: nested documents, arrays and references are what there is to see in MongoDB. Each has a few indexes, some unique, some of two fields, one inside an array.
  - `demo.measurements`: the same million rows as in the other samples.
  - The documents are made from the Sakila data the repository already uses, when the image is built. PostgreSQL loads them itself at its first start, through the functions of DocumentDB that FerretDB calls too. So there is no loader container, and no mongosh.
- **Demo:** `compose.demo.yaml` has the same behind the same profile, on the internal network, as a further connection of the guests. The connection's name and the start page say that it is FerretDB. How it is locked down, and what that stops: `docs/security.md`, "Public demo". The deploy is the owner's.
- **Docs:** README, `docs/api.md`, `docs/security.md`, `docs/hosting.md`, the roadmap, the start page's text, CLAUDE.md.

## Contract changes

All are additive.

| Where | Change | Step |
|---|---|---|
| `ServerType`, the API's server type names | New `MongoDB` | a |
| Connect request, saved connections and their validators | For MongoDB: user name and password may both be empty | a |
| `sqlDialect.ts` | MongoDB's choices (decision 11; `EncryptionMode` and `encryption.ts` stay as they are); the dialect's object names (`Collections`, `Fields`), an optional sign-in, `hasRoutines: false`, `hasSchemas: false`, no plan buttons | a |
| `TableDefinition`, `TableColumn`, `TableIndex` and the `tableDefinition` answer | `sampleSize`, `sampleCount` and `detail`, only there for MongoDB | a |
| `DbView` and the `views` answer | `viewOn` and `pipeline`, only there for MongoDB | a |
| CLAUDE.md | The licence exception (decision 2), `MongoCellValue.cs` in the list of values kept in sync | a, c |
| `QueryBatch.Columns` and the hub's batch message | May come again on a later batch, longer or with other types (decision 14) | c |
| `IQueryRunner.LimitRun` | Tells a provider how long the run may take; only MongoDB's uses it (decision 16) | c |
| `ConnectionSettings.IsReadOnly`, `IConnectionAccess` | A connection that may only read, for the providers whose servers can't be told; only MongoDB's looks at it (decision 17) | d |
| `ICollectionScriptGenerator`, five script routes (`countDocumentsScript`, `renameTableScript`, `createNewIndexScript`, `indexDefinition`, `dropIndexScript`) | The scripts that only collections have; the SQL types answer `400` "Not available for …" | f |
| `QueryStreamStats.ChangedObjects` and `changedObjects` of `CommandFinished` | What a run may have changed in the tree; only MongoDB's provider says it | d |
| `sqlDialect.ts` | `changesDocuments`: the texts of a run count documents | d |
| `sqlDialect.ts` | The editor's language `mongodb`, and `lineComment` (`//`) | e |
| The history in the browser | `documents` on an entry whose changes are documents; older entries stay as they are | e |
| `DatabaseFeature` | Nothing new; MongoDB declares a subset (decision 18) | b–g |
| Assistant | A prompt for MongoDB; `problem` in its answer, only there for MongoDB | g |
| The `completion` answer | `written` of a relation, only there for MongoDB | g |
| `ICommandLanguage`, `IDatabaseClient.Language` | What the assistant needs to know of a language that the app reads itself; null for SQL | g |
| `sqlDialect.ts` | `notSql`: the assistant's texts don't speak of SQL and tables | g |
| Compose, `compose.demo.yaml`, CI | The profile `ferretdb`; MongoDB and FerretDB containers in the API tests | a, h |

Nothing changes in the app's own database.

## Testing

- **Unit tests:** a new project `tests/MDBNavigator.Providers.MongoDb.Tests` (xUnit, no Docker): the parser above all (every method, every literal, every refusal, places of errors, the statement splitter), cell values, the flattening and the growing columns, the scripts.
- **API tests** `Mongo<Feature>Tests` against **both** a MongoDB container (`Testcontainers.MongoDb`, MIT) and FerretDB, as the MySQL tests run on MySQL and MariaDB. They need about 1 GB together and are a third part of the split run on a PC with 8 GB (CLAUDE.md). A test of something FerretDB doesn't have is in the MongoDB class only, with the reason, and the README lists what is missing.
- **The guard:** a test that the driver connects only to the given address (decision 9).
- **Architecture tests:** the new project; `MongoDB.Driver` stays out of the pure projects.
- **UI unit tests:** the dialect, the editor's tokens, completion, the growing columns in the result reducer.
- **CI** runs all of it; keep `ci.yml` and the time limits in step.
- **The tests of the other types pass unchanged** after every step.

## Steps

Each step ends with a working app, green tests and its docs updated. One commit per step on `2.15-mongodb`.

| Step | Contents | Needs |
|---|---|---|
| **2.15a** Connect and tree | Provider project, driver, the direct connection, sign-in, encryption; connect dialog, saved connections, tree with sampled fields and indexes; test projects with both servers, CI, licence exception | – |
| **2.15b** Parser | The query language as a pure library with its tests: statements, methods, literals, refusals, places | a |
| **2.15c** Reading | `find`, `aggregate`, counts, `distinct`, indexes, `explain`: streamed results, flattening, growing columns, cell values, limits, Stop | b |
| **2.15r** Fixes after the review of 2.15a | `Public` mode refuses MongoDB; no lost client for a bad database name; time limits and size limits of the app's own; no address in an error; no visit to an address in a certificate | c |
| **2.15d** Writing | Inserts, updates, deletes, indexes, collections, views; what a stopped write leaves; guests refused; tree refresh | c |
| **2.15e** Errors, messages, editor | Error describer, refusals, the editor's language | c |
| **2.15f** Scripts | The tree's menus and templates | d |
| **2.15g** Autocomplete, assistant | Completion from the sampled fields, operators, the prompt | e |
| **2.15h** Sample, demo, docs | FerretDB in Compose and the demo setup, guests, all docs | all |
| **2.15s** Fixes after the review of 2.15c–g | Samples take a small share of the shared connections and have a limit per minute; no stored value to the assistant or name to the log; errors of any length and depth; the tree in the right order | h |

## How the steps are built

As in 2.13: a strong model writes the step's plan from this spec and the code (and tries the points marked **(check)** first), a Sonnet agent builds it, the checks are run, the code is reviewed, and the step is committed on `2.15-mongodb`.

A step stops and waits for the owner when a question touches decisions 1–5, a check still fails after two rounds of fixes, or a test of another database type would have to change.

## Risks

| Risk | What we do |
|---|---|
| A parser of our own for a language people know from a real shell: something they type every day is missing. | The list above is taken from what the tree's scripts and the docs' first chapters use; an unknown method says so by name. More methods are cheap to add: each is one entry with its arguments. |
| The driver follows a replica set to an unchecked host. | Decision 9, with a test. |
| A hostile server harms the app itself, not only its own user. All four were tried with a fake server: an answer nested 2,000 levels deep (16 KB) ends the process, in the driver's first `hello` too; four bytes make the driver reserve up to 1 GB; a sign-in with 2,000,000,000 rounds keeps a core busy, also after Cancel, and one with a single round is accepted. (Read in the driver only: it doesn't check the unpacked size of a compressed answer.) | Strangers can't name a server: decision 9, `Public` mode. Who lists one in `AllowList` mode trusts it (`docs/security.md`). The real cure is under Later. What comes after the driver has limits (decision 16). |
| A command that Stop doesn't end keeps the server busy: on FerretDB every one. | `maxTimeMS` on every command, and decision 16. (FerretDB ignores it in `createIndex`, which can't be ended at all.) A stopped read keeps its user's place until the server has ended it (2.15t); the stopped commands of several users can still pile up until their time is over. The demo's PostgreSQL user under FerretDB has a `statement_timeout` of 30 seconds, which a command's own `maxTimeMS` can't lift, and the containers have limits (2.15h). |
| FerretDB differs from MongoDB in a command we use. | Both run in the tests; differences are skipped by name and documented. The demo shows FerretDB, so its failures matter most there. |
| A huge document (16 MB) in a row. | The bytes-per-row limit cuts values, as for the others, but only after the server's batch of up to 16 MB is in the app's memory. |
| The demo server's memory with one more sample. | Measured in 2.15h: about 170 MB after the start, at most 768 MB by the containers' limits. The profile is off by default. |

## Later

- Editing documents (Edit Data for a collection), a document view next to the table, a field that is missing shown apart from null.
- The plan viewer for `explain`, server activity (`currentOp`, `killOp`).
- Import CSV and Excel into a collection, and 2.16: copying between SQL tables and collections.
- **A check of the server's bytes before the driver reads them,** which would let MongoDB into `Public` mode again. A stream between the driver and the network reads one message, looks at it without recursion and hands it on. It refuses more than 48 MB (its buffer grows only as data comes), every kind of message but `OP_REPLY` and `OP_MSG` (so no compressed one), more than 100 levels, and a sign-in outside 4,096 to 1,000,000 rounds. The review's prototype did the first three: answers with 2,000 and 1,000,000 levels became ordinary errors, the first `hello` included. It was not tried with TLS. The place for it in driver 3.14.2 is `ClusterBuilder.RegisterStreamFactory`, which is internal: reaching it ties the app to one version of the driver and needs a test that notices a change. The other way is a small relay of our own between the driver and the server, which would also do the TLS and with it end the visit to a certificate's address (decision 9). The owner decides.
- `mongodb+srv` and replica sets, with a guard that checks every member.
- More of the shell: `bulkWrite`, `runCommand` with a list of allowed commands.

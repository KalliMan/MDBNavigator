# API

The HTTP endpoints, the error format, and the contract for streamed query results. For running the app and its settings, see the [README](../README.md).

- [Endpoints](#endpoints)
- [Streaming query results](#streaming-query-results)
- [How a script runs](#how-a-script-runs)

## Endpoints

All endpoints are under `/api`. With `Auth:Mode = Accounts` they require sign-in (the `mdbnav_session` cookie from `POST /api/auth/login?useCookies=true`); a request without it gets `401`. Every request must also carry an `id` header with the client's tab id. The UI generates one per browser tab and keeps it in `sessionStorage`. Connections, running queries and SignalR messages are scoped to the session `{userId}:{tabId}`, so a tab id alone never reaches another user's data. A request without exactly one `id` header gets `400`. [`MDBNavigator.API.http`](../src/MDBNavigator.API/MDBNavigator.API.http) has sample requests.

Sign-in endpoints (`/api/auth`): `settings` (anonymous: mode, sign-up, providers, email, CAPTCHA provider and Turnstile site key, and `demo`: `{ contactEmail, sessionMinutes, connectionName, violationsBeforeBlock, blockHours }` or `null`, and `assistant`: `{ providers }` or `null`), `register`, `login`, `logout`, `me`, `external/{provider}`, the signed-in user's own `account` (password, linked providers, deletion), plus Identity's `confirmEmail`, `resendConfirmationEmail`, `forgotPassword`, `resetPassword` and `manage/info`. See the [authentication spec](specs/authentication.md).

For a demo guest, `me` also returns `guest: { name, endsAtUtc, secondsLeft }` (otherwise `null`; the guest's `email` is made up), `logout` ends the session for good and deletes the guest's account at once, and `account/*` and `manage/*` answer `403`.

Demo endpoints (`/api/demo`, anonymous, only with `Demo:Enabled`; otherwise `404`). They don't need the `id` header:

| Method and path | Purpose |
|---|---|
| `POST demo/join` | The invite form. Body: `{ inviteCode, name, email, termsVersion }`, plus a `Captcha-Token` header when a CAPTCHA is set. `204` once the link is on its way, and also when the address has had its hourly number of links or belongs to a blocked visitor (then nothing is sent). `403` when the code matches none of `Demo:InviteCodes`; `400` with error codes `InvalidName`, `InvalidEmail`, `TermsNotAccepted` or `TermsChanged` (the UI showed an older text). Rate limited per IP address and hour. |
| `POST demo/sign-in-link` | A returning visitor asks for a new link. Body: `{ email, termsVersion }`, plus `Captcha-Token`. Always `204` for a valid request: an address that has never used a link, or a blocked visitor's, gets no email, and the answer doesn't say so. |
| `POST demo/start` | Body: `{ token }` from the emailed link. Signs the browser in as a new guest (the session cookie, for `Demo:SessionMinutes`). `204`; `400` when the link is unknown, used or expired; `403` "Demo access is paused for 24 hours after too many refused actions." for a blocked visitor; `429` with a message when the visitor has used today's sessions, the demo is full, or too many sessions started from the address within the hour. A refused start doesn't use up the link. |
| `POST demo/connect` | Guests only (`403` otherwise), with the `id` header. Opens the guest's connection to the demo database with the server's own settings and returns the same as `databaseConnection/connect`, with `connectionName` from `Demo:Connection:Name`. |
| `POST demo/reconnect/{connectionId}` | The same, for a guest's connection the server no longer has (an app restart): opens it again under the same `connectionId`, so the guest's tabs stay attached. The UI calls it by itself when a request answers `NotConnected`, and for Reconnect in the tree. `403` for anyone but a guest. |

Errors are returned as JSON:

```json
{ "statusCode": 400, "message": "Connection failed: password authentication failed for user \"admin\"", "details": null }
```

`details` contains the stack trace in Development only. `code` and `connectionId` are present only for errors a client can act on, and left out otherwise. Today that is `NotConnected` (status `400`, the message is unchanged), with the id of the connection the server no longer has (the API restarted, or the connection was unused past `ConnectionCache:SlidingExpirationMinutes`): `{ "statusCode": 400, "message": "Not Connected! Please reconnect.", "details": null, "code": "NotConnected", "connectionId": "..." }`. The UI reads the code, never the message, and shows one banner that offers to reconnect. Database and validation errors are `400`, a missing object is `404`, a conflict with stored data (a saved connection or saved query name already taken, the list full) is `409`, a [rate limit](security.md#rate-limits-and-captcha) is `429`, a missing or invalid CAPTCHA is `428`, and anything else is `500`. A request for something the connection's server type can't do (a feature missing from `features` in the connect result) is `400` with `Not available for MS SQL Server.` (the server type's name; a run or a table copy reports it as a failed run over the hub, with that message). A SQL Server error reads as in SQL Server Management Studio, one line for each error the server sent, so a database the login can't open gives two: `Msg 4060, Level 11, State 1: Cannot open database "x" requested by the login. The login failed.` and `Msg 18456, Level 14, State 1: Login failed for user 'u'.`. An error inside a procedure or trigger, and a compile error in the procedure, function, trigger or view the batch creates or alters, gets one more line naming it and the line in it, as SSMS shows it: `Procedure: dbo.add_order, line 12`. SQL Server's `The statement has been terminated.` follows the error it belongs to. A failed connect gives SqlClient's own message after `Connection failed: `; for a wrong user name or password SQL Server says only `Login failed for user '…'.`, on purpose.

| Method and path | Purpose |
|---|---|
| `POST databaseConnection/connect` | Body: `{ serverType, serverName, port, userName, password, databaseName?, savedConnectionId? }`. `serverType` is `PostgreSQL` or `MS SQL Server`. Tests the connection and returns `{ connectionId, connectionName, serverName, port, serverType, userName, databaseName, savedConnectionId, features }`. `features` lists, by name, what the server type can do beyond connecting and browsing the tree: `RunQueries`, `Scripts`, `Autocomplete`, `Assistant`, `Diagram`, `Plan`, `ServerActivity`, `CancelQuery`, `EditData`, `CopyTable`, `ImportCsv` (PostgreSQL has them all; MS SQL Server so far only `RunQueries`: connecting, the tree and running scripts, the rest comes step by step with roadmap 2.8). The UI offers only these; an endpoint of a feature the server type lacks answers `400` "Not available for MS SQL Server." (with the server type's name; a run or a table copy reports it as a failed run over the hub, with that message). They say what the server type supports, not what the user may do: a demo guest is still refused some of them (`403`). `databaseName` is opened whenever a request names no database (the connect test, the database list); without it, the server's default (PostgreSQL: the database named like the user; SQL Server: the login's default database, usually `master`). With an empty `password` and a `savedConnectionId`, the saved connection's [remembered password](security.md#remembered-passwords) is used (same server, port and user only; otherwise `400`); the result then carries that `savedConnectionId`, so a reconnect can send it again. After repeated failed connects, needs a `Captcha-Token` header when a CAPTCHA is set. A SQL Server connection is always encrypted, without checking the server's certificate ([security](security.md#connection-credentials)); it takes a SQL Server login and a host and port, no named instance. When the host name has several addresses (`localhost`: often `::1` and `127.0.0.1`), they are tried in order, and each but the last is first checked with a plain TCP connect of at most 2 seconds and skipped if nothing answers. This happens per request, because every request opens its own connection: a host name whose first address is dead costs up to 2 seconds a request, so type the IP address that works instead. When the [connection guard](security.md#connection-guardrails) is in `Public` mode (the default with open sign-up), an MS SQL Server connect or reconnect is refused before anything is sent: `400` "Connection failed: MS SQL Server connections aren't allowed on this server: SQL Server can send a connection on to another address, which this server's address check can't follow." (`Reconnection failed: ` on a reconnect). It counts as a failed connect. |
| `POST databaseConnection/reconnect/{connectionId}` | Same body. Replaces the settings for an existing connection id. |
| `POST databaseConnection/disconnect/{connectionId}` | Forgets the connection and cancels its running queries. |
| `GET savedConnections` | The user's saved connections, by name: `[{ id, name, serverType, serverName, port, databaseName, userName, color, hasPassword }]`. Never a password: `hasPassword` says whether one is remembered. |
| `GET savedConnections/{id}` | One saved connection. `404` if it doesn't exist or belongs to someone else. |
| `POST savedConnections` | Body: `{ name, serverType, serverName, port, databaseName?, userName, color?, rememberPassword, password? }` (`color`: `#rrggbb`, or null for automatic). `rememberPassword` is required: `true` with `password` remembers it (`400` when no key is configured). `201` with the saved connection. `409` when the name is taken (ignoring case) or the user already has 100. |
| `PUT savedConnections/{id}` | Same body; replaces all fields. `rememberPassword: false` forgets the password; `true` without `password` keeps it, unless the server, port, server type or user name changed. `200` with the result, `404`, or `409` for a taken name. |
| `DELETE savedConnections/{id}` | `204`, or `404`. Deleting an account deletes its saved connections. |
| `DELETE savedConnections/{id}/password` | Forgets the remembered password; the saved connection stays. `204`, or `404`. |
| `GET savedQueries` | The user's saved queries, by name: `[{ id, name, preview, length, updatedAtUtc }]`. `preview` is the text on one line (runs of white space become one space), cut to 200 characters; `length` is the whole text's length. The list never carries the text itself. |
| `GET savedQueries/{id}` | `{ id, name, text, createdAtUtc, updatedAtUtc }`. `404` if it doesn't exist or belongs to someone else. |
| `POST savedQueries` | Body: `{ name, text }`. The name is trimmed, at most 100 characters; the text is kept as sent, not empty or only white space, at most 100,000 characters (`400` otherwise). `201` with the saved query and a `Location` header. `409` when the name is taken (ignoring case and outer spaces) or the user already has 200. |
| `PUT savedQueries/{id}` | Same body; replaces name and text and sets `updatedAtUtc`. `200` with the result, `400`, `404`, or `409` when the name belongs to another of the user's queries. |
| `DELETE savedQueries/{id}` | `204`, or `404`. Deleting an account deletes its saved queries. |
| `GET databaseSchema/{databases\|tables\|storedProcedures\|functions\|views}/{connectionId}` | Schema objects. All except `databases` take `?database=`. `databases` lists only the databases the connection's user may open, newest first: for PostgreSQL those with the `CONNECT` privilege (a superuser gets all), without templates; for SQL Server the online ones the login has access to (`HAS_DBACCESS`), without `model` (`master`, `msdb` and `tempdb` are listed). `tables` and `views` come sorted by schema and name. SQL Server sorts procedures and functions that way too, lists every kind of function (scalar, inline and multi-statement, CLR ones included) and CLR procedures, and leaves out the built-in schemas (`sys`, `INFORMATION_SCHEMA`, `guest`, the `db_*` role schemas), the objects SQL Server ships itself and temporary tables. As in SSMS, a SQL Server login sees only the objects it has some permission on. |
| `GET databaseSchema/tableDefinition/{connectionId}?database=&schema=&table=` | Columns, indexes and constraints of a table: `columns` (`columnName`, `dataType`, `maxLength`, `isNullable`, in column order), `indexes` (`indexName`, `isUnique`, `indexType`: 0 regular, 1 unique index, 2 primary key, 3 unique constraint) and `constraints` (`constraintName`, `constraintType`). A table that doesn't exist gives empty lists. SQL Server: `dataType` is the type as SQL Server names it, with precision and scale for `decimal` and `numeric` (`decimal(10,2)`) and the scale for `time`, `datetime2` and `datetimeoffset`; an alias type keeps its own name. `maxLength` is in characters (bytes for `binary` and `varbinary`), `-1` for `max`, and null for other types; `constraintType` is `PRIMARY KEY`, `UNIQUE`, `FOREIGN KEY`, `CHECK` or `DEFAULT`. |
| `GET databaseSchema/diagram/{connectionId}?database=` | What the ER diagram draws: `{ connectionId, dataSource, databaseName, tables, foreignKeys, truncated }`. `tables` are the ordinary and partitioned tables (no views, no partitions) with `schema`, `name` and `columns` (`name`, `dataType`, `isNullable`, `isPrimaryKey`) in column order. `foreignKeys` have `name`, `fromSchema`, `fromTable`, `fromColumns` (the table that holds the key) and `toSchema`, `toTable`, `toColumns` (the table it points to), the columns paired by position; only keys whose both tables are in `tables`. A key declared on a partition, or pointing at one, is given at the partitioned table (the top-most one), once however many partitions declare it (the first by constraint name stays); the copies PostgreSQL makes of a partitioned table's own key in its partitions are left out. At most 200 tables (by schema and name): `truncated` is `true` when there were more. |
| `GET databaseSchema/completion/{connectionId}?database=` | Every name the editor's autocomplete needs, in one answer: `searchPath`, `schemas`, `relations` (tables and views, each with `schema`, `name`, `kind` and its `columns` with `dataType`), `functions` (`schema`, `name`, `kind`: function or procedure) and `truncated`. System schemas (`pg_catalog`, `information_schema`, `pg_toast*`, `pg_temp*`) are left out. Capped at 50,000 columns and 5,000 functions; `truncated` is true when a cap cut the lists. Errors as for `tables`. |
| `GET databaseCommand/{script}/{connectionId}?database=&schema=&...` | Generated SQL text: `tableRecordsScript`, `createTableScript`, `insertTableScript`, `procedureDefinition`, `viewDefinition`, and so on. Object names are always query parameters, never path segments. |
| `POST databaseCommand` | Starts a streamed query (see below). |
| `POST databaseCommand/cancel/{executionId}` | Cancels a run. Returns `204` whether or not the run still exists. |
| `GET serverActivity/sessions/{connectionId}` | The server's client sessions, as the connection's own database user sees them: `{ connectionId, dataSource, sessions: [{ pid, database, userName, applicationName, clientAddress, state, waitEvent, querySeconds, transactionSeconds, query, blockedBy: [pid] }] }`. At most 500, active ones first. The request's own session is left out. The app names its connections `MDBNavigator` (`applicationName`), so its pooled idle sessions can be told from others. `query` is cut to 2,000 characters, and is `<insufficient privilege>` for another user's query the database user may not see. Not for demo guests (`403`, "Not available in the demo."), like the rest of `serverActivity`. |
| `GET serverActivity/locks/{connectionId}` | The locks of other sessions: `{ connectionId, dataSource, locks: [{ pid, userName, database, lockType, mode, granted, relation, query }] }`. At most 1,000, those not granted first. `relation` is `schema.table` for a lock on a table of the connection's database; `query` is cut to 500 characters. |
| `GET serverActivity/tableSizes/{connectionId}?database=` | The 200 largest tables and materialized views of one database, largest first: `{ connectionId, dataSource, databaseName, tables: [{ schema, name, estimatedRows, tableBytes, indexBytes, totalBytes }], lockedTables }`. `estimatedRows` is the planner's estimate (`null` before the first analyze). Measuring a table takes a lock on it, so a table that another session holds or waits for an `ACCESS EXCLUSIVE` lock on is left out, and `lockedTables` counts those (the UI points to the lock list). The query also runs with a lock timeout of 3 seconds, set inside its own transaction; a lock wait that long is a `400` with PostgreSQL's message. |
| `POST serverActivity/cancel/{connectionId}` | Body: `{ pid }`. Cancels the query a session is running (`pg_cancel_backend`). `200` with `{ done: true }`, or `{ done: false }` when the session had already ended or is not a client session. A pid of 0 or less is `400`; so is a refusal by PostgreSQL (the database user may not signal that session), with its message. Rate limited like `POST databaseCommand`. |
| `POST serverActivity/terminate/{connectionId}` | The same, for ending the session (`pg_terminate_backend`): its transaction is rolled back and its connection closed. |
| `POST tableData/rows/{connectionId}` | Body: `{ database, schema, table, filter? }`. Opens a table for editing (Edit Data): `{ connectionId, dataSource, databaseName, schema, table, columns: [{ name, dataTypeName, category, isNullable, keyPosition, hasDefault, readOnly }], hasPrimaryKey, rows: [{ values, cut }], hasMore }`. Every value is its text form as PostgreSQL writes it (`null` for SQL NULL), so bigints, `numeric`, timestamps and JSON arrive exactly. At most 1,000 rows, in primary-key order (`hasMore` when there are more); a value of more than 10,000 characters is cut to 10,000 and its index is in the row's `cut`. `keyPosition` is the column's 1-based place in the primary key (`null` if not part of it); `hasDefault` is true for a `DEFAULT`, identity or generated column; `readOnly` is `Generated`, `Identity` (`GENERATED ALWAYS`) or `Binary` (`bytea`) for a column that can't be written, else `null`. `category` is the name of `DbTypeCategory`. `filter` is an optional `WHERE` condition (the user's own SQL, without the word `WHERE`, at most 4,000 characters, one statement); it runs in a read-only transaction with a 60-second statement timeout. Ordinary and partitioned tables only: another name is `404`; a bad filter is `400` with PostgreSQL's message. A table without a primary key is returned with `hasPrimaryKey: false` (the changes below refuse it). Not for demo guests (`403`, "Not available in the demo."). Rate limited like `POST databaseCommand`. A POST, so the filter never appears in a URL or a log. |
| `POST tableData/script/{connectionId}` | Body: `{ database, schema, table, changes }`, where `changes` is a list of `{ kind: "Insert" \| "Update" \| "Delete", key, cells: [{ column, value, original }] }`: `key` is the row's primary-key values as loaded, in key order (updates and deletes; `null` for an insert); `cells` are the columns given a value (insert; the rest get their `DEFAULT`) or the changed columns (update; `original` is the loaded value, which the apply checks); `value` and `original` are text, `null` for SQL NULL. Answers `{ script }`: the `UPDATE`/`INSERT`/`DELETE` statements an apply would run, with literal values, deletes first, then updates, then inserts, inside `begin;` ... `commit;`. Nothing is run. At most 1,000 changes. `400` for a request that can't be done as asked: more changes than that, an unknown `kind`, an unknown or read-only column, a key of the wrong length, or a table without a primary key, with a message that names the change. Same guest refusal and rate limit. |
| `POST tableData/apply/{connectionId}` | The same body. Runs all changes in one transaction, deletes, then updates, then inserts, each group in the order given. Values are sent as parameters and converted by PostgreSQL to the column's type, never written into SQL text. An update finds its row by the primary key and the `original` values of the cells it changes, a delete by the primary key: a statement that does not touch exactly one row means the row was changed or deleted since it was loaded. `200` with `{ applied: true, rowsAffected, failedChange: null, error: null }`; or, when a change failed (the database refused a value, a constraint, a row not found as loaded), `200` with `{ applied: false, rowsAffected: 0, failedChange, error }` after rolling everything back: `failedChange` is the 0-based index of the change in the list as sent, or `null` when the commit itself failed (a `DEFERRABLE INITIALLY DEFERRED` constraint or a deferred constraint trigger is checked for all changes at once, so no single change can be named). `400`/`404` for a request that can't be done as asked, as for `script`. Same guest refusal and rate limit. |
| `POST tableCopy` | Body: `{ copyId, sourceConnectionId, sourceDatabase, sourceSchema, sourceTable, targetConnectionId, targetDatabase, targetSchema, targetTable, mode }`. Starts copying one table into another database (the same or another connected server), in the background: `202 { id }` at once, progress and the outcome as hub messages ([Table copy messages](#table-copy-messages)). `mode` `Create` makes the table (it must not exist) with the source's columns, types, `NOT NULL`, defaults, identity and generated columns and primary key, then copies the rows; `Append` adds the rows to an existing table, matching columns by name. Everything on the target runs in one transaction: a copy that fails or is cancelled writes nothing. Both connections must belong to the tab's session and be PostgreSQL. `400` for a missing field, a target name over 63 characters, an unknown `mode`, or a table copied into itself; whether the tables exist and fit is found out when the copy starts and reported in `TableCopyFinished`. A copy counts as a running query for `RateLimiting:MaxRunningQueriesPerUser` (`429`). Not for demo guests (`403`). Rate limited like `POST databaseCommand`. |
| `POST tableCopy/cancel/{copyId}` | `204`. The outcome arrives as `TableCopyFinished` with status `Cancelled`. Disconnecting either connection cancels the copy too. |
| `POST csvImport/preview` | Multipart: part `options` (JSON `{ fileName?, delimiter, hasHeader, sampleIsWholeFile }`, `delimiter` `Comma` \| `Semicolon` \| `Tab` \| `Pipe` or `null` to detect it), then part `file`: the start of a CSV file (at most 1 MiB, cut after a line break) or the whole file when it is smaller (`sampleIsWholeFile`). Parses it and answers `{ delimiter, hasHeader, suggestedTableName, columns: [{ header, name, type, sample }], rows, rowCount, sampleCut }`: suggested column names, a type guessed from every row of the sample (`type` is an `ImportColumnType` name: `Text`, `Integer`, `BigInt`, `Numeric`, `Boolean`, `Date`, `Timestamp`, `TimestampTz`, `Uuid`, `Jsonb`), and the first 100 rows (values cut to 200 characters). No database is used. The file must be UTF-8. `400` with a message naming the line for a file that can't be read (rows of different lengths, a quote that never ends, not UTF-8), `413` when too large. Guests may use it. Rate limited like `POST databaseCommand`. |
| `POST csvImport/script/{connectionId}` | Multipart: part `options` (JSON `{ database, schema, table, mode: "Create" \| "Append", delimiter, hasHeader, emptyAsNull, columns: [{ source, name, type }], sampleIsWholeFile }`; `source` is the 0-based file column, `type` is required in `Create` and ignored in `Append`, file columns not listed are skipped), then part `file` as for preview. Checks the target and answers `{ script, rowsInScript, moreRows }`: the statements an import would run, with the first 1,000 rows of the sample as `INSERT` literals, inside `begin;` ... `commit;`. Nothing is run. `400` for invalid options, a file that can't be read, a missing schema, an existing table (`Create`), a column the table doesn't have or a generated column (`Append`); `404` when the table doesn't exist (`Append`). Guests may use it. Same rate limit. |
| `POST csvImport/import/{connectionId}` | Multipart: the same `options` (`sampleIsWholeFile` ignored), then part `file`: the whole file, at most 100 MiB, read as it arrives and written with `COPY` in one transaction (`Create` makes the table first; `Append` moves identity sequences after the rows). `200 { imported: true, rowsImported, error: null, line: null }`; or, when a row can't be read or PostgreSQL refuses a value, `200 { imported: false, rowsImported: 0, error, line }` after rolling everything back: `line` is the file line when known, and `error` then starts with it: `Line 4: ...`, or `Line 4, column amount: ...` when PostgreSQL names the column (its own `CONTEXT` line, which counts data rows rather than file lines, is left out). `400`/`404` as for `script`, `413` when too large. Aborting the request rolls back. Not for demo guests (`403`, before any of the file is read). Same rate limit. |
| `POST assistant/{connectionId}` | Body: `{ database, task: "Write" \| "Explain" \| "Fix", question?, sql?, error? }`. Asks the AI assistant: Write needs `question` (at most 2,000 characters), Explain needs `sql` (at most 20,000), Fix needs `sql` and `error` (at most 4,000). The table, view and column names of `database` (never rows) go along, cut to `Assistant:MaxSchemaChars`. `200 { text, sql, provider, schemaTruncated }`: `sql` is the proposed SQL (`null` for Explain and when there is none); nothing is run. The prompt names the connection's database type (PostgreSQL, or Microsoft SQL Server with T-SQL). `404` when no provider is configured; `429` for the per-minute limit or a used-up daily allowance (with `Retry-After`); `503` when no provider answered. Guests may use it. |
| `GET captcha/challenge` | Anonymous, only with `Captcha:Provider = Altcha`: a new ALTCHA challenge. Rate limited per IP address. |
| `GET /health` | Outside `/api`, anonymous: `200 Healthy` when the app's own database is reachable. |

## Streaming query results

Query results never travel in an HTTP response. They are pushed over a SignalR hub, which lets a large result render while it is still being read and lets the user cancel at any time.

**1. Connect to the hub** at `/batchCommandResult?tabId={tabId}`, using the same tab id as the `id` header (and, with accounts, the session cookie). The server sends only to that session's group (`{userId}:{tabId}`), and clients never call the hub. Connect before starting a query, because messages sent while you are not connected are lost.

**2. Start the run.** The client generates a unique `executionId` and posts:

```http
POST /api/databaseCommand
id: {sessionId}
Content-Type: application/json

{ "connectionId": "...", "databaseName": "postgres", "cmdQuery": "select * from orders; select 1", "executionId": "{uuid}" }
```

The response is `202 Accepted` with `{ "id": "{executionId}" }`. The run is queued and starts once a worker is free.

Add `"plan": "Estimate"` or `"plan": "Analyze"` to get the plan of one statement instead of running the script. The provider puts `EXPLAIN (FORMAT JSON)` (or `EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)`) in front of it. With `Analyze` the statement really runs, inside a transaction that is rolled back. The run then sends one `StatementStarted` and one result set: a single batch with one column `QUERY PLAN` (category `Json`) and one row, whose value is EXPLAIN's JSON as a string. A script that isn't exactly one statement, an `EXPLAIN` statement, a statement EXPLAIN can't take (only `SELECT`, `WITH`, `TABLE`, `VALUES`, `INSERT`, `UPDATE`, `DELETE`, `MERGE`, `EXECUTE`, `DECLARE` and `CREATE TABLE … AS` / `CREATE MATERIALIZED VIEW … AS` have a plan; the check reads the first words, so a `CREATE TABLE` without `AS` still gets PostgreSQL's own error), or a plan larger than `MaxRowBytes` ends with `CommandFinished` `Failed` and a message. An unknown `plan` value is a `400`.

**3. Receive the run's messages.** Before each statement of the script, one `StatementStarted`:

```json
{ "executionId": "...", "statementIndex": 0, "statementCount": 2, "line": 1 }
```

Then `BatchCommandResult` messages, zero or more per statement, and the messages for the Messages tab: a `StatementFinished` after each statement and a `Notice` for what the server said while it ran (see below).

`BatchCommandResult`:

```jsonc
{
  "id": "{executionId}_{resultSetIndex}",   // identifies the result set
  "executionId": "...",
  "resultSetIndex": 0,
  "statementIndex": 0,                      // the statement the result set belongs to
  "index": 0,                               // batch number within the result set
  "isFirstBatch": true,
  "isLastBatch": false,
  "truncated": false,
  "skippingRest": false,
  "fields": [ { "index": 0, "fieldName": "order_id", "category": "Number", "dataTypeName": "integer" } ],
  "rows": [ [1, "2024-01-15 00:00:00", "199.90", null] ]
}
```

- `fields` is present only on the first batch of a result set.
- A batch has up to `BatchSize` rows, fewer when its values add up to about 1 MB, so a result with wide rows comes in smaller messages.
- Every result set that returns columns ends with exactly one batch where `isLastBatch` is `true`. That batch can have no rows, which is how an empty result still delivers its columns. A result set can be a single batch that is both first and last.
- `resultSetIndex` numbers the run's result sets from 0, in the order they start, without gaps. `statementIndex` is the statement the result set belongs to, as in its `StatementStarted`. A statement that returns no columns (`INSERT`, `UPDATE`, DDL) has no result set and sends no batches; a PostgreSQL statement has at most one, an MS SQL Server batch any number. Find a statement's result sets by `statementIndex`, never by `resultSetIndex`.
- `truncated` and `skippingRest` are set only on a result set's last batch. `truncated`: the result has more rows than `MaxRowsPerResultSet` and stops here. `skippingRest`: the server is still reading the statement's remaining rows and throwing them away, so the next statement starts when that is done (see [how a script runs](#how-a-script-runs)).
- Messages of one run arrive in order.

**Statement results and notices** feed the UI's Messages tab. They are sent for normal runs, not for plan runs (`plan` set), and all of them arrive before `CommandFinished`, also when the run fails or is cancelled.

| Message | Payload | When |
|---|---|---|
| `StatementFinished` | `{ "executionId", "statementIndex", "line", "offset", "rowCount", "resultSetCount", "recordsAffected", "elapsedMs" }` | After each statement that ran to its end. A statement that fails has none; its error is in `CommandFinished`. `line` is the `line` of the statement's `StatementStarted`, and `offset` is where the statement starts in `cmdQuery`, counted in UTF-16 code units. `rowCount` is the rows the statement returned (as sent, so a result cut at the row limit counts the rows that were sent). `resultSetCount` is how many result sets it sent: `1` for a statement that returns columns, also a `SELECT` with no rows (`rowCount` 0), and `0` for DDL or an `UPDATE` without `RETURNING`; it is what tells "0 rows" from "nothing to show". `recordsAffected` is `-1` when the statement changes no rows, as for a `SELECT`. `elapsedMs` is measured from just before the statement is sent to after its result was read. For MS SQL Server a statement is a batch: `resultSetCount` counts all its result sets, `rowCount` adds up their rows, and `recordsAffected` is SqlClient's total for the batch, `-1` when nothing reported a count (as with `SET NOCOUNT ON`). |
| `Notice` | `{ "executionId", "statementIndex", "severity", "message", "detail", "hint" }` | While a statement runs (`RAISE NOTICE`, a warning), so a long function that reports progress shows it as it goes. `severity` is PostgreSQL's untranslated word (`NOTICE`, `WARNING`, `INFO`, `LOG`, `DEBUG`), whatever language the server speaks. `detail` and `hint` are `null` when the server gave none. At most 1,000 notices are sent per run; after that, one more `Notice` with severity `INFO` says `N more notices were not shown.` MS SQL Server sends what SSMS shows in its Messages tab, all with severity `INFO`, since SQL Server rates its messages by a number, not a word: `PRINT`, `RAISERROR` with severity 10 or less, warnings such as `Warning: Null value is eliminated by an aggregate or other SET operation.`, `Changed database context to '…'.` after a `USE`, and the output of `SET STATISTICS IO`; `detail` and `hint` are `null`. SQL Server holds `PRINT` output back until its buffer fills or the batch ends, so a `PRINT` before a long statement may arrive only after it; `RAISERROR ('…', 0, 1) WITH NOWAIT` is sent at once. |

A `Notice` can arrive before or after the `StatementFinished` of its statement; they are sent separately, so the client orders them by `statementIndex`. Notices are never written to the server's log (they can hold data).

**Column types** are the same for every database server. `category` is one of `Number`, `Text`, `Boolean`, `DateTime`, `Json`, `Binary` and `Other`, and decides how the UI sorts and formats the column. `dataTypeName` is what the database calls the type (`jsonb`, `numeric(10, 2)`); the UI shows it and never interprets it. A shared mapper (`DbTypeCategories`) derives the category from the .NET type, and a provider corrects only what its database knows better (PostgreSQL: `json` and `jsonb` arrive as strings). The enum is `DbTypeCategory.cs`, and the UI type is `dbTypeCategory.ts`. Change them together.

**Cell values** are JSON values chosen so nothing is lost in JavaScript:

| Database value | JSON |
|---|---|
| `NULL` | `null` |
| integers up to 32 bits, finite floats | number |
| `bigint`, `numeric`/`decimal`, `NaN`/`Infinity` | string, because a JS number can't hold them exactly |
| `boolean` | boolean |
| `timestamp`, `timestamptz`, `time`, `timetz` | string, as PostgreSQL writes them: `2026-01-22 15:19:01.785309`, `15:19:01`. `timestamptz` is always in UTC and ends with `+00`. |
| `date`, `uuid`, `text`, ... | string |
| `bytea` | string in PostgreSQL hex form, `\x0a1b...` |
| arrays | array, converted element by element |
| `hstore` | object |
| anything else (`interval`, `inet`, ranges, ...) | its text representation |

MS SQL Server's values, in the same spirit:

| SQL Server type | JSON |
|---|---|
| `tinyint`, `smallint`, `int`, `real`, `float` | number |
| `bigint`, `decimal`/`numeric`, `money`, `smallmoney` | string; `money` with two to four decimals: `12.34`, `2171.2942` |
| `bit` | boolean |
| `date`, `time` | string: `2026-01-22`, `15:19:01.7853` (trailing zeros of the fraction dropped) |
| `datetime`, `datetime2`, `smalldatetime` | string, in the layout of PostgreSQL's `timestamp`: `2026-01-22 15:19:01.785` |
| `datetimeoffset` | string, in the offset it was stored with: `2026-01-22 15:19:01.785 +01:00` |
| `uniqueidentifier` | string, upper case |
| `char`, `varchar`, `nchar`, `nvarchar`, `text`, `ntext`, `xml` | string |
| `binary`, `varbinary`, `image`, `rowversion` | string in SQL Server's hex form, `0x0A1B...` |
| `sql_variant` | the value it holds, by these rules; a `date` in it reads `2026-01-22 00:00:00` |
| `hierarchyid`, `geometry`, `geography` | their bytes, `0x...`; `SELECT col.ToString()` gives their text |
| `json`, `vector` (SQL Server 2025) | string |

A SQL Server column without a name (`select 1`) is called `(No column name)`, as in SSMS, and a CLR type's `dataTypeName` is its own name (`hierarchyid`).

The server side is `JsonCellValue.cs` (PostgreSQL) and `SqlServerCellValue.cs` (MS SQL Server), and the client type is `CellValue` in `mdb-navigator-ui/src/models/databaseCommand/result/cellValue.ts`. Change them together.

**Cut values:** with `MaxRowBytes` set, a value that would take its row past that many bytes arrives as a string: text and JSON as their first 1,000 characters followed by `… [cut: 196 KB in total]`, anything else as `[too large to show: 98 KB]`. Values of 1 KB or less are never cut. The size is the value's size as the database sent it. For MS SQL Server, `xml` is cut as text and the CLR types (`geometry`, …) as binary, and text counts as SQL Server sends it: two bytes a character for `nchar`, `nvarchar`, `ntext` and `xml`. SQL Server 2025's `json` values are never cut, whatever their size (up to 2 GB). This is `CutCellText.cs` in `Providers.Abstractions`, shared by both providers.

**4. Receive exactly one `CommandFinished` message**, which always comes after the run's last batch, `StatementFinished` and `Notice`:

```json
{ "executionId": "...", "status": "Completed", "rowCount": 1234, "recordsAffected": 0, "elapsedMs": 87, "truncated": false, "error": null, "errorOffset": null, "errorCode": null }
```

| Field | Meaning |
|---|---|
| `status` | `Completed`, `Failed` or `Cancelled`. |
| `rowCount` | Rows streamed, across all result sets. |
| `recordsAffected` | Rows changed by `INSERT`/`UPDATE`/`DELETE`, summed over the script's statements. `-1` when no statement reported a count. |
| `elapsedMs` | Time from when a worker started the run. Time spent waiting in the queue is not included. |
| `truncated` | `true` when at least one result set stopped at `MaxRowsPerResultSet`. |
| `error` | Message for `Failed` runs, including the server's detail and hint (and, for an error inside a function, its `QUERY` and `CONTEXT` lines). For a script with several statements it starts with the failing one: `Statement 2 of 5 (line 14): ...`. Batches sent before the error stay valid. A run stopped by one of the server's run limits is also `Failed`, with the reason: `Stopped after 60 seconds, this server's time limit for one run.` or `Stopped after more than 50,000 rows in total, this server's row limit for one run; the rest of the script was not run.` |
| `errorOffset` | For a `Failed` run whose error the database placed in the script: the 0-based index of that place in `cmdQuery`, counted in UTF-16 code units, so it can be used on the JavaScript string as it is. For a plan request it points into the statement, not into the `EXPLAIN` the server put in front. `null` when there is no place: runtime errors such as a division by zero, errors inside a function, a lost connection, a run limit. MS SQL Server reports a line, not a character, so its `errorOffset` is the first character on that line that isn't blank; [MS SQL Server](#ms-sql-server) below says which errors have one. |
| `errorCode` | `NotConnected` when the run could not start because the server no longer has the connection; otherwise `null`. `error` still holds the message. |

**Cancelling:** `POST /api/databaseCommand/cancel/{executionId}`. The outcome arrives as the run's `CommandFinished` with status `Cancelled`. Disconnecting a connection cancels all of its runs. Starting a run with an `executionId` that is already running cancels the earlier one.

**If the hub drops**, batches sent in the meantime are lost. A client should treat its running executions as failed and run them again once it has reconnected.

### Table copy messages

A table copy ([`POST tableCopy`](#endpoints)) reports on the same hub and in the same group as query results, so the client listens before it posts, as for queries. The `copyId` it sent identifies the copy in both messages.

| Message | Payload | When |
|---|---|---|
| `TableCopyProgress` | `{ copyId, rowsCopied, estimatedRows, elapsedMs }` | Once when the rows start (`rowsCopied: 0`), then at most every 500 ms. `estimatedRows` is the source's row estimate from the catalog, `null` when unknown (never analyzed, or a partitioned table). |
| `TableCopyFinished` | `{ copyId, status, rowsCopied, elapsedMs, skippedColumns, error, errorCode }` | Exactly once, last. `status` is `Completed`, `Failed` or `Cancelled`. On `Failed` and `Cancelled` nothing was written to the target. `skippedColumns` lists the source columns that were not copied because the target has no column of that name (append mode, `Completed` only). `errorCode` is `NotConnected` when a server no longer has the connection. |

## How a script runs

On PostgreSQL, the server splits the script into statements at its semicolons and runs them one after another on one connection, opened for the run. This is what psql does.

- **Splitting** follows psql's rules: a semicolon inside a string, a quoted identifier, dollar-quoted text, a comment, parentheses or a `BEGIN ATOMIC ... END` function body does not split. psql's backslash commands are not supported.
- **Each statement commits on its own.** To make several statements all-or-nothing, put them between `BEGIN` and `COMMIT`; a long data script is also much faster that way. A transaction still open when the script ends is rolled back, because the connection is closed.
- **The first failing statement stops the script.** Earlier statements keep their results and, outside a transaction, their changes.
- **The row limit counts per result set.** A statement that only reads (`SELECT`, `TABLE`, `VALUES`, `WITH` or `SHOW`, without `INSERT`, `UPDATE`, `DELETE` or `MERGE` in it) and runs outside a transaction is cancelled at the limit, which is immediate. Any other statement is read to its end with the remaining rows thrown away, because cancelling it would undo its changes or abort the open transaction. For a very large result that takes a while; the run can be cancelled as usual.
- **Run limits**, off unless set: `MaxRunSeconds` stops a run that takes longer, and `MaxRowsPerRun` stops it once more than that many rows have been streamed (the batch that crosses the limit is still sent). Both stop the statement in the database at once, like Cancel, and end the run as `Failed` with the reason. A run that is stopped (by a limit or by Cancel) between two statements doesn't start the next one.
- A `SELECT` that calls a function which changes data, and returns more rows than the limit, is cancelled like any other `SELECT`, and the function's changes are undone. Run it between `BEGIN` and `COMMIT` to have it read to the end.

The splitter and these rules are `PostgresScriptSplitter` and `PostgresStatementRules` in the PostgreSQL provider, with unit tests.

### MS SQL Server

On MS SQL Server the script is split into batches at `GO` lines, as SSMS and sqlcmd do, and each batch is sent as one command, as it is. A batch is what the rest of this page calls a statement: one `StatementStarted`, one `StatementFinished`, one line in the Messages tab.

- **Splitting:** a line that holds only `GO` (any case, with blanks around it and maybe a `--` comment after it) ends a batch. A `GO` inside a `/* */` comment (they nest), a `'…'` or `N'…'` string, or a `[…]` or `"…"` name doesn't split. Empty batches are dropped. A batch's `line` is that of its first character that isn't blank or a comment; its `offset` is where its text starts, comments before it included, as for PostgreSQL.
- **`GO` with a count** (`GO 5`, also `GO 1`) is refused before anything runs: `GO with a count isn't supported (line 4): each batch runs once. Repeat the batch, or loop with WHILE.`
- **Result sets:** a batch may return any number of them; each gets its own `resultSetIndex` and its own tab.
- **Errors:** SQL Server decides what an error does inside a batch. Some errors end only their statement, and the batch goes on, still sending its later result sets. The run then fails after that batch, with every error the batch raised, one line each (at most 100; then one line says how many more there were), and the rest of the script doesn't run, as with `sqlcmd -b` (SSMS would go on with the next batch). An error of severity 17 to 19 (`RAISERROR` with 17, out of memory, a full log) and a timeout stop the batch where they happen: its later result sets don't come, and results of the batch that were still in the server's buffer are lost too (with a 2-second timeout, `select 1 as a; waitfor delay '00:00:06'; select 2 as b` loses `a` as well). For all-or-nothing, use `SET XACT_ABORT ON`, or `TRY…CATCH` inside the batch.
- **Transactions:** each batch commits on its own unless the script opens a transaction, which may span batches. A transaction still open when the script ends (also after Stop, a failed batch or a run limit) is rolled back before the run reports its end; if that rollback fails, the connection is closed instead of pooled, and the server rolls back.
- **The row limit:** a cancel ends the whole batch on the server, so a batch is cancelled at the limit only when that loses nothing but the rest of that result: no transaction is open, the batch begins with `SELECT` or `WITH`, it has one `SELECT` outside parentheses (others joined to it by `UNION`, `EXCEPT` or `INTERSECT` are part of it), and none of these words appears in it outside strings, names and comments: `ADD`, `ALTER`, `BACKUP`, `BEGIN`, `BULK`, `CHECKPOINT`, `CLOSE`, `COMMIT`, `CONVERSATION`, `CREATE`, `CURSOR`, `DBCC`, `DEALLOCATE`, `DELETE`, `DENY`, `DISABLE`, `DROP`, `ENABLE`, `EXEC`, `EXECUTE`, `GRANT`, `INSERT`, `INTO`, `KILL`, `MERGE`, `OPEN`, `PRINT`, `RAISERROR`, `READTEXT`, `RECEIVE`, `RECONFIGURE`, `RESTORE`, `REVERT`, `REVOKE`, `ROLLBACK`, `SAVE`, `SEND`, `SET`, `SETUSER`, `SHUTDOWN`, `THROW`, `TRUNCATE`, `UPDATE`, `UPDATETEXT`, `USE`, `WRITETEXT`, nor `FETCH` other than in `OFFSET … ROWS FETCH …`. Any other batch is read to its end, its remaining rows thrown away (`skippingRest`); so is a `SELECT` of an unbracketed column named like one of these words (`enable`, `open`), which costs only time. (`OPEN`, `CLOSE` and `DEALLOCATE` are on the list because cursors are global by default: a batch may open a cursor that an earlier batch declared.)
- **Run limits and Stop** work as for PostgreSQL: they cancel the batch on the server at once.
- **The error's place:** SQL Server names a line of the batch, and `errorOffset` is the first character on that line that isn't blank, so the editor marks the word that starts the line. For a syntax error or an unknown column that is the line of the word at fault; for an error found while the statement ran (a division by zero, a duplicate key, a missing table), the line where the statement starts. The batch's first error decides.
  - An error inside a procedure or trigger the batch calls has no place (`null`); its message names the module and the line in it.
  - An error in the procedure, function, trigger or view the batch itself creates or alters is placed, since that text is the batch.
  - SQL Server reports an error inside a function at the statement that called it, so it is placed there.
  - An error inside dynamic SQL (`EXEC ('…')`, `sp_executesql`) comes with a line of that string, and nothing says so. When that line of the batch starts inside a string, the error has no place. When it doesn't, it is marked on the batch's line with that number, which may be the wrong line.
- **Messages:** `PRINT`, `RAISERROR` with severity 10 or less and SQL Server's informational messages arrive as `Notice` messages of their batch, with severity `INFO` (see `Notice` above). `The statement has been terminated.` is not one of them: it is part of the error it follows.

The splitter and these rules are `SqlServerScriptSplitter` and `SqlServerStatementRules` in the SQL Server provider, and the error's place is `SqlServerErrorPlace`, all with unit tests.

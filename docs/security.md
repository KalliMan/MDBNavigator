# Security

How MDBNavigator protects an instance that strangers can use: which databases they may reach, how much they may do, and how credentials are kept. Sign-in itself is designed in [specs/authentication.md](specs/authentication.md). The settings named here are listed in the README's [Configuration](../README.md#configuration).

- [Connection guardrails](#connection-guardrails)
- [Rate limits and CAPTCHA](#rate-limits-and-captcha)
- [Security headers](#security-headers)
- [Connection credentials](#connection-credentials)
- [Encryption to the database server](#encryption-to-the-database-server)
- [Remembered passwords](#remembered-passwords)
- [Public demo](#public-demo)

## Connection guardrails

The server opens database connections itself, so on an instance where strangers can sign up, a user could otherwise reach the server's own network: databases on `localhost` or a private range that are safe only because nothing outside can reach them, and cloud metadata services that hand out the server's cloud credentials. A user can't reach their own private network through someone else's server anyway, so blocking it takes nothing away from them.

| Mode | Allows |
|---|---|
| `Public` | Public internet addresses, plus `Allow` entries; no MS SQL Server (see below). The default with open sign-up. |
| `AllowList` | Only `Allow` entries, for example "only our three database servers". |
| `Off` | Any address. The default without accounts (only the local machine is served) and with closed sign-up (an admin decides who gets in). |

- Cloud metadata addresses (`169.254.169.254`, `fd00:ec2::254` and a few others) are refused in every mode, even if an `Allow` entry covers them.
- The host is resolved once and every address it resolves to is checked; the connection then goes to a checked address, so a DNS answer can't change between the check and the connection. IPv6 forms that carry an IPv4 address (`::ffff:10.0.0.1`) are judged by that address.
- A host name `Allow` entry matches what the user typed and allows whatever it resolves to. Ranges and addresses match the resolved address.
- The host must be a host name or an IP address. Unix socket paths, host lists (`a,b`) and `host:port` are refused; the port has its own field.
- **MS SQL Server is refused in `Public` mode**, before anything is sent, even when an `Allow` entry covers the host. SQL Server can answer a login with "go on to this other server" (TDS routing): Azure SQL Database's `Redirect` connection policy and Always On read-only routing work that way, and SqlClient follows it to a host and port it resolves itself, which the guard never sees. On an instance where anyone can sign up, a SQL Server anyone can set up could otherwise send the app's connection to `localhost`, a private address or a cloud metadata address. SqlClient has no setting that turns routing off, so the server type is refused instead. `AllowList` and `Off` allow SQL Server: an allow-listed server is one the administrator trusts, including where it redirects, so list only servers you control or trust (for Azure SQL Database, the `Proxy` connection policy keeps connections on the listed address). PostgreSQL has no such message and is checked as before. The public demo runs in `AllowList`.
- **MySQL and MariaDB are allowed in `Public` mode.** They too can answer a login with another address, but their driver has a switch for following it, and it is off. This was checked with a MariaDB server that redirects.
- An invalid `Allow` entry stops the app at startup, and the mode in effect is logged.
- In Docker, `localhost` is the container itself: allow the database's service name or `host.docker.internal` instead.

## Rate limits and CAPTCHA

The server opens database connections and runs queries for its users, so without limits one user could use it to guess database passwords, scan hosts and ports, or keep every query worker busy. A refused request gets `429` with a message and, where the wait is known, a `Retry-After` header. Every `RateLimiting` value can be set to `0` to switch that limit off.

- **Per user:** the limits count per signed-in user, so people behind one shared address (an office, a VPN) don't share them. Sign-in requests count per IP address, since there is no user yet. With `Auth:Mode = None` there is no user either, and the address stands in. Behind a reverse proxy, set `ReverseProxy:TrustedNetworks`, or every visitor counts as the proxy's one address.
- **Requests per minute:** connects, query runs, AI assistant requests and sign-in requests, in fixed one-minute windows.
- **Running queries:** the `QueryExecution:MaxConcurrentQueries` workers are shared by everyone, so one user may have only `MaxRunningQueriesPerUser` runs going at once. Runs still waiting in the queue count too, otherwise the queue itself could be filled. On MySQL and MariaDB a statement that doesn't stop within 1.5 seconds after Stop or a run limit loses its session (`KILL`). The app ends only the run's own session, and only over a connection that has seen it on the same server. The `KILL QUERY` that comes first, and also at the row limit, is the driver's and isn't checked like that: behind one address with several servers it can end another query of the same user. When the server refuses that for 10 seconds, as it does for a statement that spends nearly all its time inside another user's function or procedure, the run ends although the server goes on with its statement. Such a run no longer counts, while its statement keeps the server busy and one of the pool's 100 connections taken until it is done.
- **Failed connects:** after `FailedConnectsBeforeWait` failures within `FailedConnectWaitMinutes`, connects are refused for `FailedConnectWaitMinutes`, without trying the connection. Every failure counts, including a host the guardrails refuse. A successful connect doesn't reset the count, or a script could connect to a database of its own between guesses.
- The counts are kept in memory, per server instance, and start over on a restart. That is enough for one instance; several instances behind a load balancer would need a shared store.

**CAPTCHA** is off by default. With `Captcha:Provider` set, it is asked when creating an account (not for Google, Microsoft or GitHub sign-in, where the provider has checked the person already), and, in place of the wait, on every connect after `FailedConnectsBeforeWait` failures.

The browser sends the solved token in a `Captcha-Token` header. A request without a valid, unused token gets `428`, and the UI shows the CAPTCHA.

| Provider | How it works | Trade-offs |
|---|---|---|
| `Turnstile` | Cloudflare's widget; the server checks each token with Cloudflare. | Needs a free Cloudflare account and two keys. If Cloudflare can't be reached, the check fails rather than letting everyone through. |
| `Altcha` | Self-hosted proof of work: the browser spends a few seconds solving a challenge from `GET /api/captcha/challenge`, and the server checks the answer itself. | No account, nothing leaves the server; a bot can still solve it, but each attempt costs it the same seconds. Needs HTTPS (or `localhost`). |

To try Turnstile locally, Cloudflare's test keys work on any host: site key `1x00000000000000000000AA` with secret `1x0000000000000000000000000000000AA` always passes, and secret `2x0000000000000000000000000000000AA` always fails.

## Security headers

Every response carries headers that tell the browser to be strict with this site. They are set in `SecurityHeadersMiddleware`; Kestrel's `Server` header is removed.

| Header | Value | Why |
|---|---|---|
| `Content-Security-Policy` | see below | Only the app's own scripts run, so injected script can't, even if a bug lets some in. |
| `Strict-Transport-Security` | `max-age=31536000` | Browsers use only HTTPS for a year. Sent only over HTTPS, not in Development and not for `localhost`. No `includeSubDomains` or `preload`: other services on sibling subdomains may still use HTTP, and a preload entry is hard to take back. |
| `X-Content-Type-Options` | `nosniff` | The browser keeps to the declared content type, so a JSON or text answer is never run as a script. |
| `Referrer-Policy` | `strict-origin-when-cross-origin` | Other sites see only the origin, never paths or query strings (which may hold email confirmation codes). |
| `Cross-Origin-Opener-Policy` | `same-origin` | A page of another site that this app opens, or that opens it, can't reach its window. |
| `Permissions-Policy` | `camera=(), microphone=(), geolocation=()` | Browser features the app never uses stay off. |

The Content Security Policy:

- `default-src`, `connect-src` (the API and the SignalR WebSocket) and `worker-src` are `'self'`. Monaco's and ALTCHA's workers are bundled files, never `blob:` URLs. Images and fonts may also be `data:` URLs.
- `script-src 'self'`: no inline scripts and no `eval`. With `Captcha:Provider = Turnstile`, Cloudflare's `https://challenges.cloudflare.com` is allowed for its script and its iframe (`frame-src`, otherwise `'none'`).
- `style-src 'self' 'unsafe-inline'`: Monaco and the notifications set inline styles. Inline styles can't run code, so this is a small concession.
- `object-src 'none'`, `base-uri 'self'`, `form-action 'self'`, and `frame-ancestors 'none'`, so no other site can show the app inside a frame (against clickjacking).

In development the UI comes from the Vite dev server, which needs inline scripts for hot reload, so the policy only covers the UI when the API serves the built files. A reverse proxy in front of the app shouldn't add these headers a second time.

The UI's `index.html` is also sent with `Cache-Control: no-cache`, for `/` and every client-side route: the browser checks for a newer one each time, so after a deploy nobody keeps running the old UI against the new API.

## Connection credentials

Connection settings are held in server memory only, per browser tab and connection. The password is encrypted with a key that exists only in the running process. A restart drops every connection, and users reconnect.

## Encryption to the database server

Each connection says how it is encrypted and whether the server's certificate is checked, with the options people know from their own tools: pgAdmin's SSL mode for PostgreSQL, MySQL's own `--ssl-mode` for MySQL and MariaDB, and SQL Server Management Studio's Encryption and Trust server certificate for MS SQL Server.

| Server type | Option | Encrypted | Certificate checked |
|---|---|---|---|
| PostgreSQL, "SSL mode" | `prefer` (default) | if the server offers it | no |
| | `require` | always | no |
| | `verify-full` | always | yes: trusted authority and host name |
| MySQL / MariaDB, "SSL mode" | `PREFERRED` (`prefer`, default) | if the server offers it | no |
| | `REQUIRED` (`require`) | always | no |
| | `VERIFY_IDENTITY` (`verify-full`) | always | yes: trusted authority and host name |
| MS SQL Server, "Encryption" | `mandatory` (default) | always | unless "Trust server certificate" is ticked (ticked by default) |
| | `strict` (SQL Server 2022, Azure SQL) | always, TLS first | always; the tick box is disabled |

- **The defaults are as before 2.9** and protect from someone listening on the way, but not from someone pretending to be the database server: nothing is compared with the certificate. They are what lets local and Docker servers with self-signed certificates connect without extra steps. Existing saved connections, the public demo and a client that sends none of the fields use them.
- **For a database over the internet choose `verify-full`** (PostgreSQL), **`VERIFY_IDENTITY`** (MySQL and MariaDB), **or untick "Trust server certificate"** (SQL Server, or choose `strict`).
- There are no unencrypted options (pgAdmin's `disable` and `allow`, SSMS's Optional). `prefer` still works with a PostgreSQL server that has no TLS. `PREFERRED` also connects to a MySQL or MariaDB server without TLS, but most MySQL accounts can't sign in there (see below). There is no `verify-ca` (MySQL's `VERIFY_CA` either): it checks the authority but not the name, and with public authorities anyone can get a valid certificate for some name, so it looks safe without being safe.
- **For MySQL and MariaDB the app checks the certificate itself.** The driver's own check isn't used, because it also accepts an untrusted certificate from a MariaDB server that proves it knows the password's hash. The server isn't told the host name, so a hosting service that picks the database by it won't work.
- **`PREFERRED` and `REQUIRED` don't protect the password from a false server:** such a server can offer TLS with any certificate and ask for the password itself (`mysql_clear_password`), and the driver sends it. The password is encrypted then, but on its way to the false server. Only `VERIFY_IDENTITY` prevents this, because the certificate is checked before anything of the password is sent.
- **A MySQL server without TLS** refuses most accounts from another machine, because MySQL's default sign-in method would not protect the password. The message says to switch TLS on. The driver makes an exception for a server on the same machine.
- **If the app runs on Windows, a false MySQL server can ask for a Windows sign-in** (`auth_gssapi_client`). The driver would then sign in with the account the app runs as. The app gives it a target name that can't exist, which normally makes this fail before anything useful is sent, but Windows may still send an NTLM answer. With `VERIFY_IDENTITY` the certificate is checked first. The Docker image has no such account. On Windows, run the app under an account without rights on other machines, or block outgoing NTLM.
- **The connection still goes only to the address the connection guard checked.** The host name the user typed is used for one thing: it is compared with the certificate (PostgreSQL's TLS server name, which is also sent to the server in every mode so hosts that pick the database by name work, and SQL Server's `HostNameInCertificate`), and for a name that differs from the host the user can give the certificate's name apart ("Certificate name"). A host typed as an IP address is checked against the certificate's IP entries; most certificates have none, so it fails with the name message, which is right.
- **A refused certificate is never given up for an unchecked connection**, and no other address of the host is tried after it. The message says what was wrong (not for this name, expired, authority not trusted) and how to connect without the check.
- **Private authorities** (a company's own, Amazon RDS, Supabase): the administrator puts the authority's certificate (`.crt` or `.pem`) into a folder on the server. In the image it is `/app/ca-certificates`, read through `SSL_CERT_DIR` next to the system's public authorities, so those stay trusted. Mount a folder there (`-v ./my-ca:/app/ca-certificates:ro`) and restart the app: the folder is read at startup. It is not per connection, because SqlClient has no such option, and it applies to all of the app's outgoing TLS (email, sign-in providers, the assistant). On Windows the Windows certificate store is used instead.
- **Don't count on revocation.** For PostgreSQL, MySQL and MariaDB it is not checked (no CRL or OCSP lookup), so a certificate that was withdrawn but hasn't expired is still accepted. For SQL Server it is up to SqlClient, which does look it up on Windows and has no setting for it.
- **A weaker choice forgets the remembered password** (see [Remembered passwords](#remembered-passwords)).

## Explain Analyze

`EXPLAIN ANALYZE` measures a statement by running it. The server always runs it inside a transaction and rolls the transaction back, and the UI asks first when the statement may change data. A rollback undoes the statement's changes to the data, but not everything: sequence values stay used, and anything done outside the database (`dblink`, a function that writes files or sends messages) stays done. It is an ordinary run otherwise: the same run limits, rate limits and database permissions apply, so on the public demo it can only read.

On MS SQL Server a transaction alone isn't enough, because a trigger can end it. So for Explain Analyze the server:

- **refuses** a batch with `COMMIT`, `ROLLBACK`, `EXEC`, DDL, `TRUNCATE`, an administrative statement, or `OPENQUERY`, `OPENROWSET` or `OPENDATASOURCE` in it, before anything is sent (`SqlServerScriptSplitter.NotForAnalyzeWords`);
- **opens the transaction many times over**, so a trigger's own `COMMIT` commits nothing, and with `IMPLICIT_TRANSACTIONS`, so that what runs after a trigger's `ROLLBACK` is in a transaction again;
- **waits for the rollback and checks it**: a row written inside the transaction shows whether it was undone, committed, or ended before the batch did. The run says so, also after Stop or a time limit, and never reports success without the server's answer. Without one the connection is closed, and SQL Server then undoes the changes when it ends the session, unless a trigger committed them: the run can't tell, and says so.

What is undone is every change the batch and its triggers make to tables in that transaction. What can stay:

- identity and sequence values stay used;
- a trigger that commits until no transaction is left makes everything before it permanent. The run then fails and says so;
- a trigger that does `ROLLBACK` and then changes and commits something keeps that change. The run says that it may have;
- what a trigger, or a procedure it calls, does on another server or outside the database (a linked server, `xp_cmdshell`, mail) may stay, and the run can't see it. A view can hide an `OPENQUERY` too, whose text runs on the other server.

A trigger's `ROLLBACK` without an error of its own ends an ordinary run with Msg 3609; Explain Analyze may not show that error, only the message above. A memory-optimized table can't be read or updated in such a transaction without a hint (Msg 41368): write `WITH (SNAPSHOT)` after its name. A batch that Explain Analyze runs can't set the isolation level `SNAPSHOT` either (Msg 3951), because the transaction has already begun.

On MySQL and MariaDB, Explain Analyze takes only queries, and runs them in a read-only transaction: the server refuses every change to a table or a sequence in it, also by a function the query calls, and also to a table without transactions (MyISAM, Aria, MEMORY). So the UI doesn't ask first. A query with `INTO OUTFILE` or `INTO DUMPFILE` is refused, because MariaDB would write the file. What isn't a table's data isn't stopped: a function the query calls can still write a file (`SELECT … INTO OUTFILE`) or change a global setting (`SET GLOBAL`), as in any run with the same rights.

Explain, without Analyze, never runs anything on PostgreSQL and SQL Server. MySQL and MariaDB can call a function of the query while they plan it (MySQL in a subquery of constants; MariaDB also with constant arguments, in a derived table or an `IN` subquery). So a query is explained in a read-only transaction too. A change (`INSERT`, `UPDATE`, `DELETE`, `REPLACE`) or a query with `FOR UPDATE` can't be explained in one; it gets an ordinary transaction, which is rolled back, so what a function writes to a table without transactions while the server plans such a statement stays, and the sequence values it takes stay used. On SQL Server the switch that makes it answer with plans (`SHOWPLAN_XML`) is checked with a harmless statement before the batch is sent, and it can't be switched off from inside a batch. The session is put back after every plan run, or its connection is closed, so no later run is affected.

SQL Server's cached plans remember the parameter values they were compiled for, possibly from someone else's query. The server takes those out of the plan (`ParameterCompiledValue`).

## Remembered passwords

Off unless `SavedConnections:PasswordKey` is set. Then the connect dialog offers "Remember password" for a saved connection, and the server keeps that password encrypted with AES-GCM in the app database.

- The password never comes back to the browser. To connect with it, the UI sends the saved connection's id with an empty password, and the server decrypts it for that connect only.
- It is used and kept only for the server, port, server type and user name it was typed for. Changing any of them in the saved connection forgets it, so a saved entry can't be pointed at another server to collect the password.
- A weaker [encryption choice](#encryption-to-the-database-server) forgets it too: no certificate check where it was checked, less encryption (`prefer` after `require`), or another certificate name. Otherwise a stolen session could switch the check off and have the app send the password to someone in between. Connecting with a remembered password and such a choice is refused as if there were none ("Password is required."); a stronger choice keeps and uses it.
- Each value is bound to its saved connection and its owner, and the key is not in the database. A copy of the database file alone doesn't reveal the passwords; keep backups of the key apart from backups of the database.
- Changing or removing the key makes every remembered password unusable (users are asked for it again, and saving replaces it). There is no re-encryption.
- A wrong key (not base64, or not 32 bytes) stops startup.

Generate a key with `openssl rand -base64 32` (PowerShell: `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))`) and set it with `dotnet user-secrets set SavedConnections:PasswordKey <key> --project src/MDBNavigator.API`, or as the environment variable `SavedConnections__PasswordKey`.

On an instance with open sign-up, setting the key means the server holds strangers' database passwords. Leave it unset there unless that is intended.

## Query history

The history of runs is kept in the browser only (`localStorage`, one list per signed-in user; `sessionStorage` for a demo guest). The server stores no query text. A list holds at most 200 runs and 2 MB; a run longer than 50,000 characters is not recorded. Anyone who can use the browser profile can read it, as with any site data, so on a shared computer use **Clear history**. A demo guest's list is removed when the session ends and before the next one starts, so a later guest in the same browser tab never sees it. Deleting the account clears the list in the browser where the account is deleted; another browser keeps its list until it is cleared there or the site's data is removed.

## Server activity

The activity view reads `pg_stat_activity`, `pg_locks` and table sizes, and can cancel a query or end a session, all as the connection's own database user. The app adds nothing to what that user may see or do: PostgreSQL hides other users' query text from a user without the right to see it and refuses to signal sessions the user may not signal. The app only signals client sessions, never its own request or a background process, and it names its own connections `MDBNavigator` (`application_name`) so a DBA can tell them from others. In the public demo the view is off (the endpoints answer 403 to a guest): all guests share one database role, so each would see the others' queries. The list refreshes itself only while it is on screen and stops after 15 minutes without use, so an open tab does not keep the connection's cached password alive for ever.

On MS SQL Server the view reads the server's `sys.dm_…` views, with the same rules: the login's own rights decide. Other sessions, with their query texts, need `VIEW SERVER PERFORMANCE STATE` (SQL Server 2019: `VIEW SERVER STATE`), and ending one needs `ALTER ANY CONNECTION`; without them the app shows which permission is missing, or the server's refusal. SQL Server gives the number of a closed session to the next one that connects, often at once, and `KILL` knows only the number. So the request carries the session's start, and the app checks both in the same batch right before the `KILL`, and leaves another session under that number alone. A session that is still logging in, which SQL Server shows with the same start for all, is neither listed nor ended. What remains is the moment between the check and the `KILL`, because SQL Server lets no condition be put on `KILL` itself, and two logins that get the same number within the same 3 milliseconds, the precision of the start. The number in the statement is always an integer the app has parsed, never text from the request.

On MySQL and MariaDB the view reads the server's process list, InnoDB's transactions and locks and, on MySQL, `performance_schema`, with the same rules. Without `PROCESS` the server lists only the user's own sessions and no transactions, and the app names the missing privilege; MySQL's lock list also needs `SELECT` on `performance_schema`. Stopping another user's query or session needs `CONNECTION_ADMIN` or `SUPER` (MariaDB: `CONNECTION ADMIN`), and MySQL keeps the sessions of an account with `SYSTEM_USER` from users without it; users may always stop their own. A session's number grows while the server runs, but starts again after a restart, and one address can lead to several servers (a load balancer, a proxy), where the same number is another session. So the request carries a key made from the session's number, user and client address and the server's name, port and id, and the app checks it on the same connection right before `KILL QUERY` or `KILL`, which therefore reach the server the list came from. That holds behind an address that forwards whole connections (a TCP load balancer); a proxy that sends each statement on its own way and answers `KILL` with its own numbers (ProxySQL, MaxScale's read/write split) can't be checked this way. Between the check and the `KILL` only a restart could give the number to someone else, and a restart also ends that connection. The number in the statement is always an integer. The app never lists or stops its own request's session, the event scheduler or the server's own threads.

## Editing table data

The Edit Data tab changes rows as the connection's own database user; the database decides what is allowed. Values are sent to the server as parameters and converted by PostgreSQL to each column's type, never written into the SQL text, and table and column names come from the database's own catalog and are quoted. All changes of one apply run in one transaction: if one fails, or an update or delete no longer finds its row as it was loaded, nothing is written. When the connection is lost during the commit, or no answer reaches the browser, nobody can tell whether the changes were saved: the tab then says that they may have been, closes the review, and warns when the same changes are applied again. A browser can also repeat a request by itself after a dropped connection; the server runs it only once (`Idempotency-Key`, see [api.md](api.md#endpoints)). The optional filter is the user's own SQL condition, as in a query tab; it runs in a read-only transaction with a 60-second statement timeout. Rows and values are not logged. In the public demo the tab is off (the endpoints answer 403 to a guest): the demo's database user can't write anyway.

On MS SQL Server the same rules hold, with these differences. A text goes to the server only in the one form that it reads back as exactly that value, whatever the session's language; a value that the column would round, cut or store as other characters is refused, and the message never repeats it. A column that is masked for the login is read-only, and a table with such a key column too, because the login sees the same made-up key in several rows. SQL Server has no read-only transaction, so the filter runs in a transaction that is always rolled back, and it is checked first: T-SQL needs no semicolon between two statements, so a filter whose parentheses, quotes or comments don't match is refused, and can't end the condition it stands in. `OPENQUERY`, `OPENROWSET` and `OPENDATASOURCE` are refused too: they reach another server or a file, where the rollback undoes nothing. What code of the database's own does, such as a function or a view in the filter, has the login's rights, as in a query tab, and may reach outside as well. A delete goes by the row's key, on both servers: it isn't refused when someone else has changed the row meanwhile. A trigger can end the transaction it runs in, so on SQL Server each statement runs inside many nested `BEGIN TRANSACTION`s, where a trigger's `COMMIT` saves nothing by itself, and a marker row tells afterwards whether something was committed. When something was committed, or the server gives no answer, the answer says that the changes may have been saved, instead of promising that they were not. The script shown for review has the same statements without this guard, and says so when the table has triggers.

On MySQL and MariaDB texts are sent as parameters too. Numbers, dates, times and binary keys are written into the SQL, after a check that lets through only the characters such a value is made of. A value that the column would round, cut or read as another one is refused, as is a NULL for a column that doesn't allow it, and the message never repeats a value; so are JSON that MySQL would keep with other digits or without a member, and a JSON change that it wouldn't carry out. The apply runs in strict mode whatever the server's `sql_mode` says, and without `NO_BACKSLASH_ESCAPES`, under which the driver's parameters would be stored with extra backslashes, and `EMPTY_STRING_IS_NULL`, under which an empty text would become NULL. The filter runs in a read-only transaction, so a function it calls can't change a table, and it is checked first, by the rules of the session's `sql_mode`: with a semicolon, an executable comment (`/*! … */`), a `DELIMITER` line, or brackets, quotes or comments that don't close it is refused, and can't end the condition it stands in. A function can still do what isn't a table's data, such as write a file, if the database user may. Tables whose engine can't roll back are read-only here. A trigger that writes to such a table is the exception to "nothing is written": that write stays when an apply fails, and the message says so.

## Copying tables

Copy Table runs as the two connections' own database users: the source user must be able to read the table, the target user to create it or insert into it. Rows go from one server to the other through the API (PostgreSQL's `COPY`, SQL Server's bulk insert, `INSERT` statements for MySQL and MariaDB) and are not stored or logged. Table and column names come from the catalogs and are quoted; types and default expressions are copied as the source's catalog writes them, so the target database decides whether it accepts them. On the target everything runs in one transaction (a new table on MySQL and MariaDB: below), so a failed or stopped copy writes nothing. When the connection is lost during the commit, nobody can tell, and the copy says that it isn't known. A copy counts against the per-user limit of running queries. In the public demo it is off (the endpoints answer 403 to a guest): the demo's database user can't write anyway.

On MS SQL Server, values that the source login sees only masked are never copied, nor computed columns of a table that has such values, because the target would hold made-up ones. If the table has a row-level security policy, only the rows that login may see are copied, and the result says so. A trigger of the target table, or of the target database when a table is made, can commit the copy's transaction: a marker row in the same transaction shows that, as for edited rows, and the copy then says that its rows stayed, or, when the server can no longer be asked, that it isn't known. A server-wide trigger, or one the login may not see, isn't looked for. The source gets only `SELECT`s, and no isolation level or transaction stays on a pooled connection.

On MySQL and MariaDB values are written into the `INSERT` statements as digits, as dates and numbers in quotes that the source server itself formatted (a timestamp is formatted by the app, from the seconds the source gives), or as hexadecimal bytes; long ones are parameters. No text of a table ever stands in a statement as text. The server's file import (`LOAD DATA LOCAL`) stays off. MySQL can't undo a `CREATE TABLE`, so a new table is filled under a random name that begins with `_mdbnavigator_` and is renamed at the end; the only table a copy ever drops is the one with that random name. When the server can't be reached for that, or the app itself is ended during a copy, the table stays, with the rows copied so far and readable by whoever may read the database, and the message, if there is still one, names it; it can be dropped. Before the app drops it over a new connection, it checks that it reached the same server. The new table isn't encrypted on disk unless its server encrypts every table; if the source is, the result says so. A trigger of an existing table can write to a table that can't undo changes, which no transaction covers: the copy says so when the server reports it, or when nobody could see the rows being undone. An error text of the server can quote a value: the user sees it, the log gets only its number.

## Importing CSV files

Import CSV writes as the connection's own database user; the database decides what is allowed. The file is read as it arrives and written with PostgreSQL's `COPY`, into temporary tables of SQL Server, which are gone with the import's connection, or into MySQL and MariaDB with `INSERT` statements (never `LOAD DATA LOCAL`, which stays switched off in the driver): the app never stores it on disk, keeps it whole in memory, or logs it or its name. A refused value is in the answer, not in the log. Types come from a fixed list, never from text in the request, and table and column names are always quoted. Everything runs in one transaction (a new MySQL or MariaDB table is filled under a temporary name instead, and dropped when the import fails), so a bad row, a refused value or a stopped upload writes nothing, except what a trigger wrote to a MySQL or MariaDB table without transactions; then the answer says so. If the connection to the database breaks during the commit, the answer says that the rows may be there. A file can have at most 100 MB and one row at most 1 MB. The upload is a multipart request carrying the tab's `id` header like every API call, so another site can't send one without a CORS preflight, which the API doesn't grant. In the public demo, guests may preview a file and see the script, which only parses the first 1 MB and reads the catalog; the import itself answers 403 to a guest before any of the file is read.

## AI assistant

The assistant in the query bar (Write SQL, Explain, Fix) is off unless `Assistant:Providers` names at least one AI service. It sends that service the user's own text (the request, the SQL, the database's error) and the **names and types** of the database's tables, views and columns, cut to `Assistant:MaxSchemaChars`. Never rows, results, function bodies or passwords. For MySQL and MariaDB the prompt also names the product and its major and minor version (`MySQL 8.4`, `MariaDB 11.8`), built only from the numbers parsed out of the version text the server sends, never from that text itself, which a server can fill with anything. The schema comes from the same read the editor's autocomplete uses, as the connection's own database user, so it holds only what that user may see.

- **To whom:** the services in `Assistant:Providers`, tried in order; the dialog names them, and the demo terms say that text goes to them. The planned setup is Cloudflare Workers AI first and Groq second, both running `gpt-oss-120b`; both state that they don't train on API data, which is why they were chosen. Any service with an OpenAI-compatible chat API fits.
- **Keys are secrets** (user secrets or environment variables), the server's own: users never bring or see one. A service's address (Cloudflare's contains the account id), the prompt, the answer and an error body are never logged; a failed service is logged by name and reason only.
- **Answers are never run.** They only go into the editor, where the user reads them first. Text in a table name that tries to steer the model can at worst produce SQL the user sees before anything happens.
- **Limits:** per minute (`RateLimiting:AssistantRequestsPerMinute`, per user), and per UTC day for the whole server, per user and per guest session (`Assistant:RequestsPerDay`, `RequestsPerUserPerDay`, `GuestRequestsPerDay`), counted in memory, so a restart starts them again. They exist because the free services have daily allowances of their own; the server-wide limit is set below them, so users see this message rather than a provider's error. A request no service answered doesn't count. A refused assistant request is not a demo violation: it is no attack on the database.
- **The demo:** guests may use it, with the smaller guest allowance. The demo terms (`DemoTerms.Version`) say what is sent.

## Logs

No row value goes into the app's log. The messages of a database can name one ("The duplicate key value is (…)", "invalid input syntax for type integer: …"), and so can .NET's own. So of a failed query, copy or request the log has only the kind of error, the server's error number or SQLSTATE (for a network error its code, such as `ConnectionRefused`, `HostNotFound` or `TimedOut`, never its message), and for an error nobody expected the place in the code; the app's own messages are logged as they are. The user still gets the full message in the browser.

## Public demo

`compose.demo.yaml` turns the Compose setup into an instance strangers may use: they run any SQL they like, but only against the bundled sample databases, and only to read (`docker compose -f docker-compose.yml -f compose.demo.yaml up -d --build`). Caddy in front gives it HTTPS; how the project's own demo is hosted: [hosting.md](hosting.md).

Why not let guests use their own databases instead: the server would then connect anywhere for anyone, and could be used to guess passwords on, or probe, other people's servers, from the demo's address.

**The PostgreSQL database**

- Guests connect as `demo_reader`, which may read Pagila and `demo.measurements` and nothing else: no writing, no creating (Pagila's dump gives everyone `CREATE` on `public`; that is taken back), no temporary tables, no large objects, no other database.
- `rewards_report()` runs as its owner, the superuser, so guests can't call it. Nor `pg_cancel_backend` and `pg_terminate_backend`: guests share one role and could end each other's queries.
- Only `demo_reader`, only to `pagila` and only from the app's network may log in (`docker/sample-db/demo/pg_hba.conf`). The superuser is refused over the network even with its password. No password is checked for `demo_reader` there: any PostgreSQL role can change its own password, and a guest who did would lock everyone else out.
- Any role can also change its own default settings (`ALTER ROLE ... SET`, inside `BEGIN READ WRITE`). A guard in the database container puts `demo_reader`'s back every 10 seconds and logs a warning when they had been changed: `default_transaction_read_only = on`, `statement_timeout = 30s`, `idle_in_transaction_session_timeout = 60s` and `log_statement = all`.
- Every statement `demo_reader` runs is logged (`docker compose logs sample-db`), to look back at what someone tried.
- `temp_file_limit = 1GB` caps the disk one session's sorts and hashes may use; guests can't change it.
- The database is on an internal Docker network: only the app reaches it, and it has no way out to the internet.
- There is nothing to reset: guests can't change anything.
- Import CSV's preview and script work for guests (they parse an upload of at most 1 MB and read the catalog); the import is refused before the file is read.

**The MS SQL Server database** (only with `COMPOSE_PROFILES=mssql`; `docker/sample-db-mssql/demo/lock-down.sql`)

- SQL Server 2022 **Express**: free, also in production, limited to 1 CPU socket or 4 cores, about 1.4 GB of cache and 10 GB per database. It is not open source; `ACCEPT_EULA` in `docker-compose.yml` accepts Microsoft's licence for whoever starts it. It is never part of the app's image.
- Guests connect as `demo_reader`, here **a user of the database `sakila` only, not a login of the server** (a contained user). A SQL Server login may change its own default language and database without any permission, and all guests share this one: one guest could give all others errors in another language, or lock them out. It may read (`SELECT`), see definitions (`VIEW DEFINITION`) and plans (`SHOWPLAN`), and it can't connect to another database.
- **`sakila` is read-only** (`SET READ_ONLY`), so nothing in it can change, whatever the rights: no data, no objects, no user, no password. A table lock (`TABLOCKX`) holds up nobody either.
- **`sa` is switched off** as the last step of the load, so no login with more rights is left, inside the network either; its password in `.env` then opens nothing. Nothing needs one afterwards: to change something, the volume is deleted and loaded again. Cumulative updates install without it.
- Guests may use temporary tables. `tempdb` is capped at 1 GB plus 512 MB of log, so no query can fill the disk; one that tries gets error 1105. The others may get it too while such a query runs (at most `MaxRunSeconds`).
- A query uses one CPU (`max degree of parallelism` 1). Express has no Resource Governor; what limits a guest is the container (one CPU, 2 GB), SQL Server's own memory limit (1,400 MB) and the app's run limits.
- Guests see only their own session (no `VIEW SERVER STATE`). What they can see of each other: the names (and, of a global `##table`, the rows) of temporary tables that exist at that moment, and the names of files in the container, not their contents.
- Errors that any query can cause (no space, no memory) are not written to SQL Server's own error log, which has no size limit: a loop of them would otherwise write to the disk all the time.
- **Every statement the app sends is logged**, as on PostgreSQL: an Extended Events session writes them to `/var/opt/mssql/log/demo_statements*.xel`, at most 50 MB, the oldest file deleted first. How to read them: [hosting.md](hosting.md#13-ms-sql-server).
- It is on the same internal network as PostgreSQL: only the app reaches it, no port is published, and it has no way out.
- If it is down or still loading, guests work with PostgreSQL alone and see a message that the other connection failed.

**The app**

| Setting | Demo | Default |
|---|---|---|
| `ConnectionGuard:Mode`, `Allow` | `AllowList`, `sample-db` and `sample-db-mssql` | from `Auth` |
| `QueryExecution:MaxRunSeconds` | 60 | 0 |
| `QueryExecution:MaxRowsPerResultSet` | 50,000 | 100,000 |
| `QueryExecution:MaxRowsPerRun` | 50,000 | 0 |
| `QueryExecution:MaxRowBytes` | 1 MB | 0 |
| `QueryExecution:MaxConcurrentQueries` | 4 | 8 |
| `RateLimiting:MaxRunningQueriesPerUser` | 1 | 3 |
| `RateLimiting:QueriesPerMinute` | 20 | 60 |
| `ConnectionCache:SlidingExpirationMinutes` | 60 | 480 |

A long statement is stopped by `demo_reader`'s `statement_timeout` (30 s), with PostgreSQL's own message. A guest can `SET statement_timeout = 0`. That lasts one run (each run opens its own connection, and Npgsql resets the session when the connection goes back to its pool), and within that run `MaxRunSeconds` stops it. `QueryExecution:CommandTimeoutSeconds` stays off: it would race the `statement_timeout`, and when it wins the guest sees only "Exception while reading from stream". SQL Server has no such setting per user, so there `MaxRunSeconds` (60 s) is what stops a long query, an endless loop (`WHILE 1 = 1 …`) included.

For MySQL and MariaDB, `QueryExecution:MaxRowBytes` doesn't protect the app's memory: the driver loads a row whole before the app can cut it. A text of 50 MB takes about 200 MB. The server's `max_allowed_packet` limits a value's size. The demo has no MySQL server, so no setting changes.

**The containers:** the app may use 512 MB and one CPU, PostgreSQL 1 GB and one CPU, MS SQL Server 2 GB and one CPU. Logs are rotated at five files of 10 MB per container.

**HTTPS and the server**

- **Caddy** (`docker/caddy/Caddyfile`) gets the certificates from Let's Encrypt and renews them, redirects HTTP to HTTPS and the other names (`MDBNAV_REDIRECT_DOMAINS`; on the project's demo the bare domain and `www.`) to the demo's address, and passes requests on to the app. It adds no security headers (the app sets them) and removes its own `Server` and `Via` headers from every answer, its redirects and error pages included.
- **Cloudflare only answers DNS:** its proxy is off, so TLS ends on the demo's server and Cloudflare never sees guests' emails or cookies. Turning the proxy on would need Caddy's `trusted_proxies` with Cloudflare's ranges, or every visitor would get a Cloudflare address.
- **Visitors' addresses:** Caddy replaces any `X-Forwarded-For` a visitor sends with the address it sees. The app believes forwarded headers only from `proxy-net`, the network that holds just Caddy and the app (`MDBNAV_PROXY_SUBNET`, which is also `ReverseProxy:TrustedNetworks`).
- **IPv4 only:** no name has an `AAAA` record. Docker passes IPv6 connections to a container from an address of its own, so every IPv6 visitor would share one address and its limits.
- **No request logging in Caddy:** no access log, and three more of its logs are off because each records the visitor's address: the error log (with the whole URL, when the app can't answer, e.g. while it restarts), the reverse proxy's warnings (with the headers, when a visitor drops the connection mid-answer) and failed TLS handshakes. URLs carry invite codes and sign-in links, and addresses are personal data. Caddy still logs its certificates and its own problems; the app's log says what went wrong with a request.
- **Compression only for the UI's files** (`/assets/*`): compressing an answer that holds a secret next to text a visitor controls can leak the secret (BREACH).
- **Reachable from outside:** ports 80 and 443, and SSH with keys only (no passwords, no root). The provider's firewall allows nothing else; it sits outside the server because Docker's published ports bypass a firewall on the server itself. The app's port 8080 is published on `127.0.0.1` only, the database not at all.
- **Updates:** the system's security updates and Docker's packages install by themselves every day, with a reboot at 04:30 UTC when one needs it. Every Sunday at 03:30 UTC, `deploy/update.sh` rebuilds the images on fresh base images (.NET, PostgreSQL 17, SQL Server 2022, Caddy 2.11) and restarts what changed. MS SQL Server is stopped while the images are built, so the build has its memory. It doesn't pull new code. NuGet and npm packages are updated in the repository. If that rebuild fails, the old containers keep running and the owner gets an email (`deploy/notify-failure.sh`): nothing else would show that the fixes stopped arriving. It is sent with `curl` through the SMTP account of the app's emails; the password reaches `curl` on its standard input, never as an argument, the connection must be TLS, and the email holds only the build's output.
- **No backups:** the visitor list must be gone 90 days after the last visit, as the demo terms promise, and a backup would keep it longer. Everything else is rebuilt from the repository and the server's `.env`.
- **Data Protection keys** (they sign the sign-in cookies) are stored unencrypted in the SQLite file, which the log warns about at every start. Whoever can read that volume already controls the server, so they are not encrypted further.

**Guests** (`Demo` settings, off unless `Demo:Enabled`)

Sign-up stays closed. Someone the owner invites opens `/?code=<invite code>` (the public start page), presses "Try the demo", gives a name and an email, agrees to the demo terms, and gets a sign-in link by email. The link opens a page with a Start button, and Start begins a session of `Demo:SessionMinutes` (10).

- **The invite codes** (`Demo:InviteCodes`) are secrets of at least 16 characters, each with a name (LinkedIn, CV, ...). A given code is compared in constant time against all of them. Changing or blanking one stops only the links that carry it; returning visitors don't need a code. The code isn't checked before the form is sent, so the start page can't be used to test codes without a CAPTCHA. Each visitor keeps the name of the link they first came by (`demo_visitors.invite_name`), and the owner's "new visitor" email names it.
- **The emailed link** proves the address: the visitor is recorded only when a link is used, so nobody can put a name on someone else's email, and the visitor list holds only confirmed addresses. A link works once, for 30 minutes, and only its SHA-256 hash is stored. Nothing happens when the link is merely opened (a mail scanner may do that); the session starts with the Start button.
- **One throwaway account per session:** no password, an email at the reserved `.invalid` domain, role `Guest`. The session cookie expires with the session and is never renewed; on every request a guest's session is also checked in the database, so a session that ended early stops at once. When it ends (time up, or End the demo), the account is deleted with everything it had: saved connections, saved queries, cached credentials, running queries, through the same clean-up as deleting an account. A background job does this within a minute of the end, and also removes links after a day.
- **Guests have no account page** and can't use Identity's `manage` endpoints, so a guest account can't be given a real email or a password and kept.
- **The demo connection** is opened by the server (`POST /api/demo/connect`) with `Demo:Connection`, so its password never reaches the browser. After an app restart it is reopened the same way (`POST /api/demo/reconnect/{connectionId}`), without asking the guest for a password they never had. The connection shows its server, user and database, like any other. With `Demo:SqlServerConnection` set, the MS SQL Server sample is opened next to it in the same way (`?sqlServer=true`).
- **Limits:** `SessionsPerVisitorPerDay` (3 within 24 hours), `MaxActiveGuests` (10), `SessionsPerIpPerHour` (3, counting only starts that worked). Sessions start one at a time, so the counts can't be raced. A refused start leaves the link usable.
- **Email can't be used to flood someone:** a CAPTCHA (ALTCHA in `compose.demo.yaml`), `LinkRequestsPerIpPerHour` (10), and at most `LinkEmailsPerAddressPerHour` (3) links to one address within an hour. More are not sent, and the answer is the same.
- **The contact form** (`POST /api/demo/contact`, `/contact` in the UI) lets a visitor write to the owner without seeing the owner's address. It sends an email to `Demo:OwnerEmail` and stores nothing; neither the name, the address, the message nor an SMTP server's answer goes into the log (a failure is logged with the exception's type only). The visitor's address is the email's `Reply-To`, never its `From`, so "Reply" answers the visitor and the mail still passes DMARC; it isn't confirmed by a link (that would be another email to a stranger's address), and the email says so. A line break in the name or the address is refused, so nothing reaches a header, and no copy goes to the visitor, so the form can't be used to send mail to strangers. Against a flood: the CAPTCHA, `ContactMessagesPerIpPerHour` (3) and `ContactMessagesPerDay` (30, in total, in memory: a restart begins a new count). The total matters most: the sign-in links use the same mail account, and its daily quota must not run out. The email is sent before the answer (unlike the links) so the visitor learns when it failed; a failed one gives its place in the total back.
- **Nothing tells who has visited:** a returning visitor's link request gets the same answer whether or not the address is known, and every email is sent after the answer, so the timing doesn't tell either.
- **Personal data:** the visitor list (name, email, the terms' version and when they were agreed to, visits) is deleted 90 days after the last visit, a promise in the terms, so the clean-up runs even after the demo is switched off. Names and emails never go into the log; the owner gets them by email (`Demo:OwnerEmail`) for every new visitor.
- **Visits are counted without keeping anything about visitors:** `demo_daily_counts` holds four totals a day (start page opened, visitors, links sent, sessions started). To count a browser once a day, its address and user agent are hashed with a random key; key and hashes stay in memory, are replaced every day, and are never stored or logged. No cookie is set. "Visitors" is therefore an estimate: a restart counts someone again, and bots that don't say so count too. The start page's footer says that visits are counted. Only an admin sees the totals.
- The per-address counts are kept in memory, like the rate limits, and start over on a restart.

**Violations and blocks** (`Demo:ViolationsBeforeBlock`, 20; `Demo:BlockHours`, 24)

What the server refuses a guest is counted per session. At 20, the session ends at once (and any other running session of the same visitor), the account is deleted as usual, the visitor's email can't start sessions or get links for 24 hours, and the owner gets an email with the name, the email and the counts. The run that ended it says so in its Error tab; the UI also checks the session every 30 seconds and then shows `/demo/ended`. The start page names the rule.

- **Counted:** permission errors (SQLSTATE `42501`, and `25006`: a write in `demo_reader`'s read-only transactions), a guest calling `account/*` or `manage/*` (the UI never does); every failed connect or reconnect and every host the guard refuses; the run's time and row limits, PostgreSQL's `statement_timeout`, `temp_file_limit` and connection limit (`57014`, `53400`, `53300`), "a query is already running", the failed-connect wait or its CAPTCHA, and the per-minute connect and query limits. The provider decides which database errors are refusals (`IDatabaseErrorDescriber.Classify`). For MS SQL Server they are the errors that only mean "not allowed" (`229`, `230`, `262`, `297`, `300`, `916`, `2571`, `3505`, `3906` a read-only database, `4834`, `5812`, `6102`, `8189`, `15247`, `27219`) and its limits (`-2` the command timeout, `1222` a lock timeout, `701`, `1101`, `1105`, `1204`, `1827`, `8645`, `8649` the query governor's cost limit, `8651`, `9002`). The errors SQL Server words as "does not exist or you do not have permission" (`1088`, `3701`, `5011`, `15151`, `15406`, `15517`) are not counted: SQL Server hides on purpose which of the two it is, and a typo is a mistake. For MySQL and MariaDB they are `1044`, `1045`, `1095`, `1142`, `1143`, `1227`, `1290`, `1345`, `1419`, `1792`, `1836` and `3554`, and the limits `-1` (the command timeout), `1040`, `1104`, `1114`, `1203`, `1205` (a lock wait), `1226`, `1461`, `1969` and `3024` (the time limits). Errors that the server also gives for a name that doesn't exist are not counted here either (`1370` for a function or procedure, `3530` and `1959` for a role). Two exceptions: `1142` and `1044` are how nearly every refusal reads, so a mistyped table or database name that the user has no right on counts too.
- **Not counted:** mistakes (syntax errors, missing tables), Cancel, results cut at `MaxRowsPerResultSet` (`select * from demo.measurements` is fine), expired connections. SQL is never scanned for keywords.
- The demo connection goes through the same connect, so if a sample database is down, the failed connect and a guest's retries count too (one per session start when MS SQL Server is stopped); nobody retries 20 times in a session.
- Counts are in memory, per session, and start over on a restart. Blocks are in the database (`demo_visitors.blocked_until_utc`). The block refuses starts with a message; a link request for a blocked email gets the usual answer and no email, so the answer doesn't tell which emails are blocked.
- **No IP addresses are stored.** An address block is undone with a VPN in a minute, and storing addresses would be one more piece of personal data to explain. A block stops casual misuse and tells the owner; if someone keeps coming back with new emails, the owner blanks the invite code that visitor came by (the owner's email names it). What keeps the demo safe is the read-only role, the guard and the limits above.
- The log says only "Demo guest blocked after 20 refused actions (... permission, ... connection, ... limit)": no name, email or account id.

**What remains possible:** `SET work_mem` to a large value lets one query use a lot of memory; the container limit caps it, and at worst PostgreSQL restarts. Guests see each other's query text in `pg_stat_activity`. On MS SQL Server, up to four guests with heavy queries share one CPU and one `tempdb`, so for up to a minute others may wait or get error 1105. All of this is accepted for public sample data.

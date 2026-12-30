# Roadmap

What's planned for MDBNavigator, in order. Phases are done roughly in sequence, but a release doesn't wait for a whole phase: the project goes public after Phase 0 and a few Phase 1 items.

Size: **S** about a day, **M** a few days, **L** a week or more.

## Already done

Streamed query execution over SignalR (batches, cancellation, row limit, parallel workers), a virtualized result grid, a schema tree with script generation, PostgreSQL identifier quoting and readable errors, cached connection passwords that expire and are kept encrypted, same-origin production hosting, type-aware lint, .NET 10.

## Phase 0: Foundation

Needed before anything goes public. Each sub-phase is one reviewable step. Phase 0 is done.

### 0.1 Authentication, part 1

Design: [specs/authentication.md](specs/authentication.md).

| Step | Contents | Size |
|---|---|---|
| **0.1a** Backend core | Accounts with ASP.NET Core Identity and EF Core in the app's own SQLite database (`ConnectionStrings:AppDb`), migrations at startup, Data Protection keys in the database, HttpOnly session cookie, the `/api/auth` endpoints and `me`, `Auth:Mode` (`Accounts` or `None`), `Auth:SignUp` (`Open` or `Closed`), seeded first admin, lockout, rate limiting on the auth endpoints. The API and the SignalR hub require sign-in; sessions become `userId:tabId`. | L |
| **0.1b** Social login | Google, Microsoft and GitHub, each switched on only when configured. An external login is linked to an existing account only when the provider has verified the email. | M |
| **0.1c** Email | Email confirmation and password reset over SMTP, only when SMTP is configured. | M |
| **0.1d** UI | `react-router`, a slim top bar with the user menu, the sign-in, create account, check inbox, email confirmed, forgot password and reset password pages, a return to sign-in on 401, the Vite dev proxy (same origin). | L |
| **0.1e** Account page | Change or set password, linked providers, delete account. | M |

### 0.2 Authentication, part 2

| Step | Contents | Size |
|---|---|---|
| **0.2a** Connection guardrails | Configurable: a public instance blocks private, loopback and cloud metadata addresses; self-hosted installs reach their private-network databases (off, or an allow-list). | M |
| **0.2b** Rate limiting | Limits on connecting and running queries, per user, including how many queries one user may run at once. Repeated failed connects lead to a short wait. | S–M |
| **0.2c** CAPTCHA | Optional, off by default: Cloudflare Turnstile or self-hosted ALTCHA (`Captcha:Provider`), on creating an account and after repeated failed connects. | M |
| **0.2d** Security headers | Content Security Policy (allowing Turnstile when it's used), HSTS and the usual headers. | S |

### 0.3 Tests

| Step | Contents | Size |
|---|---|---|
| **0.3a** UI unit tests (Vitest) | Reducers, `batchBuffer`, `formatCell` and the grid's other pure functions (Vitest, in Node). The auth context has no unit tests: it is glue around the API, whose sign-in flows the API tests cover, and testing it would need a DOM. Plan: [plans/0.3-test-gaps.md](plans/0.3-test-gaps.md). | S–M |
| **0.3b** Provider tests (xUnit) | PostgreSQL identifier quoting, the scripts built in C#, `JsonCellValue`, the script splitter. Plan: [plans/0.3-test-gaps.md](plans/0.3-test-gaps.md). | M |
| **0.3c** API tests (xUnit) | The API against a real PostgreSQL: sign-in, accounts, connections, schema, scripts with names that need quoting, queries, limits, saved connections, the demo, plus email confirmation, password reset, closed sign-up and lockout. Plan: [plans/0.3-test-gaps.md](plans/0.3-test-gaps.md). | M |

### 0.7 Modular structure

Numbered 0.7 because it was added later (2026-11-14), but done **before 0.4**: there is no production database to migrate yet, and the Dockerfile and CI are then written once, for the final layout.

Today one core project (`MDBNavigator.Application`) holds three unrelated problems, saved connections live in the accounts project, and the PostgreSQL provider references the whole core. The target is three modules, each about one problem, plus a small contract project for database providers:

```
src/
  Shared/     MDBNavigator.SharedKernel            handler interfaces, decorators, errors, session id
  Providers/  MDBNavigator.Providers.Abstractions  what a database provider must offer
              MDBNavigator.Providers.PostgreSQL
  Modules/
    Accounts/     MDBNavigator.Accounts                    sign-in, providers, email, account page
    Connections/  .Contracts  .Domain  .Application  .Infrastructure   connect, guard, cache, saved connections
    Workbench/    .Domain  .Application  .Infrastructure               schema tree, scripts, running queries, saved queries
  MDBNavigator.API
tests/
```

Rules: inside a module, Infrastructure → Application → Domain, and Application also uses its Contracts and the SharedKernel (since 0.7h; before, Domain and Application were one Core project). Between modules only `.Contracts` (Workbench → Connections); nothing references Accounts. Providers reference only `Providers.Abstractions`. Accounts is one project, because it is almost entirely ASP.NET Core Identity wiring and a core would be nearly empty. Not part of this: the Result pattern with ProblemDetails (it changes the error contract with the UI), and minimal APIs instead of controllers.

| Step | Contents | Size |
|---|---|---|
| **0.7a** Build setup and layout | Projects move to `src/` and `tests/` under their current names. Shared build settings (`Directory.Build.props`, warnings are errors in Release), every NuGet version in `Directory.Packages.props`, a pinned SDK (`global.json`), `MDBNavigator.slnx`. No behavior change. Plan: [plans/0.7a-build-setup-layout.md](plans/0.7a-build-setup-layout.md). | S |
| **0.7b** API smoke tests | xUnit against the running app and a real PostgreSQL: sign in, connect, load the tree, run a query, saved connections. They show that the moves below change nothing (the first part of 0.3c). Plan: [plans/0.7b-api-smoke-tests.md](plans/0.7b-api-smoke-tests.md). | S–M |
| **0.7c** Provider contract | `MDBNavigator.Providers.Abstractions`: what a provider must offer, as three interfaces (read the schema, generate scripts, run queries) instead of one. The PostgreSQL provider references only it and becomes `MDBNavigator.Providers.PostgreSQL`. Plan: [plans/0.7c-provider-contract.md](plans/0.7c-provider-contract.md). | S–M |
| **0.7d** Own handler interfaces | `MDBNavigator.SharedKernel` with command and query handler interfaces, injected directly, and decorators for logging and validation. MediatR is removed (this was 0.6c). Plan: [plans/0.7d-handler-interfaces.md](plans/0.7d-handler-interfaces.md). | S–M |
| **0.7e** Connections module | Connect, reconnect and disconnect, the connection guard, the cache, the failed-connect wait, saved connections and remembered passwords, with its own database context. Deleting an account clears the user's data through an interface that each module implements, instead of the accounts code reaching into other tables. Plan: [plans/0.7e-connections-module.md](plans/0.7e-connections-module.md). | M |
| **0.7f** Workbench module | The schema tree, script generation, running and cancelling queries. The query run becomes a class of its own that can be tested without the queue. Plan: [plans/0.7f-workbench-module.md](plans/0.7f-workbench-module.md). | M |
| **0.7g** Accounts module | `MDBNavigator.Infrastructure.Accounts` becomes `MDBNavigator.Accounts`. What is left of `Application`, `Domain` and `Infrastructure` is removed. Also the dependency rules as a test (`tests/MDBNavigator.Architecture.Tests`). Plan: [plans/0.7g-accounts-module.md](plans/0.7g-accounts-module.md). | S |
| **0.7h** Layers as projects | Each module's Core project is split into a Domain and an Application project, so the Clean Architecture layers are projects of their own and the compiler enforces their order (Infrastructure → Application → Domain). Accounts stays one project. The architecture tests learn the layers, and a Domain project may use no packages. The API's `Core` folder becomes `Errors`. No behavior change. Plan: [plans/0.7h-layer-projects.md](plans/0.7h-layer-projects.md). | S |
| **0.7i** Entities that keep their rules | `SavedConnection` and `SavedQuery` change only through their own methods (private setters, `Create`, `Update`, `RememberPassword`, `ForgetPassword`), which trim and check the values; the rule that a remembered password belongs to one server and login moves into the entity. Their limits move to the Domain projects. New `tests/MDBNavigator.Domain.Tests`. No behavior change. Plan: [plans/0.7i-rich-entities.md](plans/0.7i-rich-entities.md). | S–M |

### 0.4 Docker

| Step | Contents | Size |
|---|---|---|
| **0.4a** Single image | The API serving the built UI, one multi-stage Dockerfile. Replaces both broken Dockerfiles. Also: a setting for the proxies whose `X-Forwarded-*` headers are trusted (today only a proxy on the same machine is, so behind a proxy in another container every visitor counts as one IP and HSTS is not sent), and a health endpoint. Plan: [plans/0.4a-single-image.md](plans/0.4a-single-image.md). | M |
| **0.4b** Compose setup | The app with its `data` volume (SQLite), plus Postgres with a sample database (Pagila, and one table of about a million rows to show streaming and cancel). Runs with one command. With accounts and a seeded admin: `Auth:Mode = None` serves only requests from the same machine, which a browser outside the container is not. Plan: [plans/0.4b-compose.md](plans/0.4b-compose.md). | S |
| **0.4c** CI | GitHub Actions: build, lint, tests, image. Plan: [plans/0.4c-ci.md](plans/0.4c-ci.md). | S–M |

### 0.5 Live demo

| Step | Contents | Size |
|---|---|---|
| **0.5a** Demo database and limits | `compose.demo.yaml`: connections only to the bundled sample database, as a read-only role (`demo_reader`) that only the app's network may use; every other login is refused. The role's settings are put back when a guest changes them, its statements are logged, and the database has no way out to the internet. New run limits for every instance, off by default: time per run, rows per run, and bytes per row (larger values are cut). Container memory, CPU and log limits. No reset is needed: guests can't write. Plan: [plans/0.5a-demo-database-limits.md](plans/0.5a-demo-database-limits.md). | M |
| **0.5b1** Invite links and guests | Sign-up stays closed. An invite link with a secret code (changeable) opens a short form: name, email and the demo terms. A sign-in link by email starts a 10-minute guest session, already connected to the sample database; then the guest is signed out and the account deleted. Returning visitors sign in by email, up to 3 sessions a day; at most 10 guests at once. Guests get no account page. The owner gets an email for every new visitor. The visitor list is kept for 90 days after the last visit. Plan: [plans/0.5b1-guest-access.md](plans/0.5b1-guest-access.md). | L |
| **0.5b2** Violations and blocks | Refused actions in a guest session (permission errors, refused connections, limit hits; not mistakes like syntax errors) are counted: 20 end the session and block the visitor's email from the demo for 24 hours. No IP addresses are stored: a block is easy to get around with a VPN, and the demo's safety comes from the read-only database and the limits, not from blocks. The owner gets an email for every block. Plan: [plans/0.5b2-violations-blocks.md](plans/0.5b2-violations-blocks.md). | M |
| **0.5b3** Start page | With the demo on, visitors who aren't signed in see a public start page instead of the bare sign-in page: what MDBNavigator is, screenshots or a short video, the GitHub link, and "Try the demo" with the invite link, so a recruiter sees the project without signing up. Several invite codes, each with a name (to start with: LinkedIn, CV, Friends), instead of one: changing or removing one code stops only its links, and each visitor (and the owner's "new visitor" email) shows which link they came from. Plan: [plans/0.5b3-start-page-invite-codes.md](plans/0.5b3-start-page-invite-codes.md). | M |
| **0.5c** Hosting | The demo on a small server (Hetzner, 2 vCPU and 4 GB, in the EU) at `demo.mdbnavigator.com`, with `mdbnavigator.com` redirecting there for now: Caddy in `compose.demo.yaml` for HTTPS with Let's Encrypt, DNS at Cloudflare without its proxy, the mail records for sending through Brevo, the provider's firewall and SSH keys only, automatic security updates and a weekly rebuild with fresh base images, and an uptime monitor. Step by step: [hosting.md](hosting.md). Plan: [plans/0.5c-hosting.md](plans/0.5c-hosting.md). | M |
| **0.5d** Rebuild failure notice | When the server's weekly rebuild fails, the owner gets an email with the last lines of the run (`deploy/notify-failure.sh`, started by systemd's `OnFailure=`). Before, a failed rebuild went unnoticed: the old containers keep running and the uptime monitor stays green. Plan: [plans/0.5d-rebuild-failure-notice.md](plans/0.5d-rebuild-failure-notice.md). | S |
| **0.5e** Visitor counter | The owner sees how many people open the demo's start page each day, how many ask for a link, and how many start the demo, on the account page. Only daily totals are stored: no cookies, no addresses. Plan: [plans/0.5e-visitor-counter.md](plans/0.5e-visitor-counter.md). | S |
| **0.5f** Contact form | Visitors of the demo can write to its owner from the page (`/contact`, linked on the start page and in a guest's top bar), without an email program and without seeing the owner's address. The message is sent as an email to `Demo:OwnerEmail` with the visitor's address as `Reply-To`; nothing is stored. Limited by the CAPTCHA, 3 messages an hour per IP address and 30 a day in total (the sign-in links share the mail account's quota). Plan: [plans/0.5f-contact-form.md](plans/0.5f-contact-form.md). | S |
| **0.5g** New start page | The public start page shows the app at work: the supported databases with their logos, three short movies (Ask AI, copying tables, converting a procedure), the two-minute tour, the main features with pictures, and how to run it yourself. Plan: [plans/0.5g-start-page.md](plans/0.5g-start-page.md). | M |
| **0.5h** Website | `mdbnavigator.com` is a website of its own: static pages from `website/`, on GitHub Pages, with the content of 0.5g. The demo keeps its address and gets a small start page. Plan: [plans/0.5h-website.md](plans/0.5h-website.md). | M |
| **0.5i** Topic pages | Four public pages for `mdbnavigator.com`, each about one thing people search for: copying tables from SQL Server to PostgreSQL, converting a T-SQL procedure, a SQL Server client in the browser for Mac and Linux, and a GUI for FerretDB. Plain HTML without scripts, in `website/public/`, not part of the app's image. The website of 0.5h publishes them. Plan: [plans/0.5i-topic-pages.md](plans/0.5i-topic-pages.md). | M |

### 0.6 Cleanups

| Step | Contents | Size |
|---|---|---|
| **0.6a** | Remove the stray root `package.json`/`package-lock.json`. | S |
| **0.6b** | Hide "MS SQL Server" in the connect dialog until its provider exists. | S |
| **0.6c** | Replace MediatR with our own handler interfaces. Moved to 0.7d: the module split touches every handler anyway, and the smoke tests of 0.7b show that nothing changed. | S–M |
| **0.6d** | Provider sign-in and the sending of account emails come from the owner's NuGet package `Gatehouse.Accounts` instead of MDBNavigator's own copy. `Email:AppBaseUrl` is renamed to `Email:FrontendBaseUrl`. Plan: [plans/0.6d-gatehouse-accounts.md](plans/0.6d-gatehouse-accounts.md). | S |

## Phase 1: Basics

What users expect from any SQL tool. The UI refresh comes first, so the grid work and everything after it is built on the new look.

### First steps

| Step | Contents | Size |
|---|---|---|
| **1.1** UI refresh | A compact IDE look: light and dark theme as Tailwind color tokens, system fonts, a restyled top bar, connection tree, query tabs that show their server and database, a query bar with Run and Stop, a denser result grid and status bar. Each server has its own color. Plan: [plans/1.1-ui-refresh.md](plans/1.1-ui-refresh.md). | M |
| **1.2a** Saved connections: storage | Saved connections per user in the app database (name, server, port, default database, user, color), a CRUD API under `/api/savedConnections`. With `Auth:Mode = None` they belong to the local user. Plan: [plans/1.2a-saved-connections-storage.md](plans/1.2a-saved-connections-storage.md). | M |
| **1.2b** Saved connections: connect dialog | The saved list in the connect dialog: save, edit, delete, connect from a saved entry (password typed each time), a color picker. Plan: [plans/1.2b-saved-connections-dialog.md](plans/1.2b-saved-connections-dialog.md). | M |
| **1.2c** Remember password | Optional, encrypted with AES-GCM and a key from `SavedConnections:PasswordKey` (environment variable or user secrets). Only offered when the key is set. Plan: [plans/1.2c-remember-password.md](plans/1.2c-remember-password.md). | M |
| **1.2d** Switch server or database | Change a query tab's server or database from the query bar: menus with the connected servers and their databases. The editor text is kept, and the status bar says where the results came from. Plan: [plans/1.2d-switch-server-database.md](plans/1.2d-switch-server-database.md). | M |
| **1.3a** Result grid: select and copy | Select a range of cells, rows or columns (mouse and keyboard) and copy it as tab-separated text. Result columns carry a database-neutral type (`category`, `dataTypeName`). First unit tests (Vitest). Plan: [plans/1.3a-select-copy.md](plans/1.3a-select-copy.md). | M |
| **1.3b** Result grid: resize and cell viewer | Drag a header edge to resize a column, double-click it to fit; columns are virtualized too. Double-click a cell to see its full value, JSON formatted. Plan: [plans/1.3b-resize-cell-viewer.md](plans/1.3b-resize-cell-viewer.md). | M |
| **1.3c** Result grid: sort and filter | Sort by a column and filter across all columns, on the loaded rows. Plan: [plans/1.3c-sort-filter.md](plans/1.3c-sort-filter.md). | M |
| **1.3d** Result grid: tabs and export | One tab per result set, a Table or CSV view, and CSV and JSON download. Plan: [plans/1.3d-tabs-export.md](plans/1.3d-tabs-export.md). | M |
| **1.3e** Run scripts statement by statement | The server splits a script at its semicolons and runs the statements one after another, as psql does. The row limit counts per result set, a failing statement stops the script and is named with its line, and the status bar shows the running statement. First backend unit tests (xUnit). Plan: [plans/1.3e-run-statements-one-by-one.md](plans/1.3e-run-statements-one-by-one.md). | L |
| **1.4a** UI polish: visible defects | The tree shows short, calm column types; tab arrows only when the tabs don't fit; the editor starts at 40 % of the height; numbers are right-aligned and dates and times are written as PostgreSQL writes them; the connect dialog's wording and button order. Plan: [plans/1.4a-ui-fixes.md](plans/1.4a-ui-fixes.md). | M |
| **1.4b** UI polish: form controls | One style for inputs, selects, checkboxes, buttons and notices, used by the connect dialog, the account page and the sign-in pages. The connect dialog is tighter (Host and Port on one row), and the account page has the top bar. Plan: [plans/1.4b-form-controls.md](plans/1.4b-form-controls.md). | M |
| **1.4c** UI polish: surfaces and identity | Light theme tones that can be told apart, the tab's server and database first in the status bar, and empty states: no query open (with a New query button), no results yet, statements without rows, and an Error tab for a failed statement. Plan: [plans/1.4c-surfaces-empty-states.md](plans/1.4c-surfaces-empty-states.md). | S–M |
| **1.5** Error position | The place PostgreSQL reports for a failed statement is marked in the editor, and the Error tab (from 1.4c) names the line and column, shows the line and jumps to it. Errors inside a function show PostgreSQL's `QUERY` and `CONTEXT` lines. Plan: [plans/1.5-error-position.md](plans/1.5-error-position.md). | S–M |
| **1.6** Autocomplete | The editor suggests the connected database's own names: tables and views after `from` and `join`, the columns of the statement's tables, columns after `alias.`, a schema's tables after `schema.`, and functions. One request per database (`GET databaseSchema/completion/{connectionId}`) fills a browser cache that lives five minutes and is dropped after `create`, `alter`, `drop` or `rename`. Plan: [plans/1.6-autocomplete.md](plans/1.6-autocomplete.md). | M–L |
| **1.7** Messages panel | A Messages tab after the result tabs: per statement the rows returned or changed and the time it took, and the notices and warnings PostgreSQL sent while it ran, shown while the statement is still running. Two new hub messages, `StatementFinished` and `Notice`. Plan: [plans/1.7-messages-panel.md](plans/1.7-messages-panel.md). | S–M |
| **1.8** Query history | Every run is remembered in the browser (not on the server): the last 200 per user, with where and when it ran and how it ended. A History dialog in the top bar searches them, filters by server, shows one in full, copies it and opens it in a new tab. Plan: [plans/1.8-query-history.md](plans/1.8-query-history.md). | S–M |
| **1.9** Auto-reconnect prompt | When the server no longer has a connection the browser still shows as open (it restarted, or the connection sat unused past its lifetime), one banner under the top bar says so and offers Reconnect and Disconnect, instead of a red toast for every click. A connection with a remembered password reconnects by itself. The server marks this error with the code `NotConnected`. Plan: [plans/1.9-auto-reconnect.md](plans/1.9-auto-reconnect.md). | S |
| **1.10** Saved queries | Save the editor's text under a name (Save in the query bar) and open it in a new tab from "Saved queries" in the top bar. Kept in the app's database with the account (a `WorkbenchDbContext` of its own), up to 200 per user. Plan: [plans/1.10-saved-queries.md](plans/1.10-saved-queries.md). | S–M |
| **1.11** Accessibility basics | The tree, its menus, the workspace tabs and the dialogs work with the keyboard (arrow keys in the tree, Enter or the menu key for a node's menu, focus held in dialogs, Delete closes a tab); landmarks, a skip link, ARIA fixes and contrast. jsx-a11y lint rules, and an axe-core scan with keyboard checks in CI. The ER diagram stays mouse-only. Plan: [plans/1.11-accessibility.md](plans/1.11-accessibility.md). | M |
| **1.12** Workspace tabs | Pin a tab, move it by dragging or with Ctrl+Shift+arrow, rename and duplicate a query, close others, to the right or all, middle-click closes, and a + button for a new query. Closing several asks once when edited texts would be lost. Order and pins are kept over a reload since 1.13. Plan: [plans/1.12-workspace-tabs.md](plans/1.12-workspace-tabs.md). | M |
| **1.13** Restore the workspace | After a reload or a restart of the browser the workspace comes back: connections (without passwords), query tabs with their text, diagram, activity and Edit Data tabs, order, pins and the active tab. Kept in the browser (sessionStorage per browser tab, localStorage per user, written by one tab at a time); Log out forgets it. Results are not kept. Plan: [plans/1.13-restore-tabs.md](plans/1.13-restore-tabs.md). | M |

## Phase 2: Standing out

| Feature | Size | Notes |
|---|---|---|
| **2.1** EXPLAIN plan viewer | M | The query plan as a tree, with the expensive steps highlighted. Explain (F7) and Explain Analyze (Shift+F7, rolled back), as an indented tree with expensive steps and bad row estimates marked. Plan: [plans/2.1-explain-plan-viewer.md](plans/2.1-explain-plan-viewer.md). |
| **2.2** ER diagram | M–L | Built from the foreign keys. Show diagram in a database's menu opens a tab with its tables (up to 200) as boxes with columns and the foreign keys as lines, laid out by `@dagrejs/dagre`, with zoom, pan, draggable tables and a schema filter. Positions are not saved and there is no image export yet. The tab strip also holds other workspace views ([plans/shared-workspace-views.md](plans/shared-workspace-views.md)). Plan: [plans/2.2-er-diagram.md](plans/2.2-er-diagram.md). |
| **2.3** Server activity view | M | Running sessions, cancel or kill a query, locks, table sizes (`pg_stat_activity` and related views). A tab per server (Sessions, Locks, Table sizes); not for demo guests. Plan: [plans/2.3-server-activity.md](plans/2.3-server-activity.md). |
| **2.4** Edit table data | L | Edit Data in a table's menu opens a tab with its rows (up to 1,000, an optional filter): edit cells, set NULL, add and delete rows, review the statements, apply them in one transaction that stops when a row changed since it was loaded. Tables with a primary key; not for demo guests. 2.4a backend, 2.4b UI. Plan: [plans/2.4-edit-table-data.md](plans/2.4-edit-table-data.md). |
| **2.5** Copy a table between PostgreSQL databases | M | Copy Table… in a table's menu copies it to another database or connected server, as a new table (columns, types, defaults, identity, generated columns, primary key) or into an existing one (columns matched by name). Rows go server to server with COPY in one target transaction, with progress and Stop; a background run like a query run. Not for demo guests. 2.5a backend, 2.5b UI. Plan: [plans/2.5-copy-table.md](plans/2.5-copy-table.md). |
| **2.6** AI assistant | M | Ask AI in the query bar writes SQL from a description or explains a query; the Error tab's Suggest a fix proposes a corrected statement. Answers only go into the editor, never run. Free OpenAI-compatible AI services tried in order (Cloudflare Workers AI, then Groq), set by the server's keys (`Assistant:Providers`), off until set; only the text and table and column names are sent, with per-minute and daily limits; demo guests may use it. 2.6a backend, 2.6b UI. Plan: [plans/2.6-ai-assistant.md](plans/2.6-ai-assistant.md). |
| **2.7** Import CSV into a table | M | Import CSV… in a table's menu (adds rows) or a database's Tables menu (a new table): delimiter detected, column names and types suggested from the first 1 MB, columns mapped by name. Open as script shows the `CREATE TABLE` and `INSERT` statements; Import streams the whole file (up to 100 MB) into `COPY` in one transaction. Demo guests get the preview and the script, not the import. 2.7a backend, 2.7b UI. Plan: [plans/2.7-import-csv.md](plans/2.7-import-csv.md). |
| **2.8** MS SQL Server | L | A second provider behind `IDatabaseProvider`, with everything PostgreSQL has: tree, scripts, runs split at `GO` lines, errors and messages, autocomplete, ER diagram, plan viewer (showplan XML), server activity (no Cancel: T-SQL can't cancel another session's query), edit data, copy (SQL Server to SQL Server) and import CSV. Built in fourteen small steps, 2.8a–2.8n, each with its own plan, by agents, committed on the branch `2.8-sql-server`. The last step adds it to the public demo: SQL Server Express with Sakila as a second read-only connection for guests, which one setting switches off. Spec: [specs/sql-server.md](specs/sql-server.md). |
| **2.9** Encryption and certificate checks | M | The choices of the users' own tools in the connect dialog: pgAdmin's SSL mode for PostgreSQL (`prefer`, `require`, `verify-full`), and SSMS's Encryption (Mandatory, Strict) and Trust server certificate for MS SQL Server. Until now every certificate was accepted; that stays the default. Private authorities go into a folder on the server. 2.9a backend, 2.9b UI. Plan: [plans/2.9-tls-certificates.md](plans/2.9-tls-certificates.md). |
| **2.10** MySQL and MariaDB | L | A third provider behind `IDatabaseProvider`, built in small steps as 2.8 was, each with its own plan. One provider for both servers, tested against both, with everything PostgreSQL has. Steps 2.10a–2.10m, built by agents and committed on the branch `2.10-mysql`. Spec: [specs/mysql.md](specs/mysql.md). All of it is built. |
| **2.11** Copy a table across database types | L | Between PostgreSQL, MS SQL Server and MySQL/MariaDB. Each provider translates its column types to and from one shared set, so a later database needs one translation, not one per pair. Shows the target table, and what has no exact match, for review before anything is written; a difference that depends on a value stops the copy instead. A new table gets its columns, `NOT NULL`, the primary key and automatic numbering; tables and rows only. Demo guests get the review and the script. Steps 2.11a–2.11k, each with its own plan, built by agents and committed on the branch `2.11-copy-across-types`. Spec, with the known limits: [specs/copy-across-types.md](specs/copy-across-types.md). All of it is built. |
| **2.12** Convert a procedure, function or view | M | Convert to… in its menu: the AI assistant rewrites the definition for another database type. A review shows the new statement with a list of things to check; then it opens as a script, or the app creates it on the target, also in place of an object of that name. Views between all types, procedures and functions between PostgreSQL, MS SQL Server, MySQL and MariaDB. The definition goes to the AI service, which the user is told first. Not for demo guests. 2.12a the conversion, 2.12b creating it, 2.12c the dialog. Built. Plan: [plans/2.12-convert-with-ai.md](plans/2.12-convert-with-ai.md). |
| **2.13** SQLite | L | Files from a folder the administrator sets up, shown as the databases of one connection; off by default, read-only unless allowed. Everything PostgreSQL has where SQLite has it, the copy of 2.11 included; no server activity. A query must not reach other files (`ATTACH`, `VACUUM INTO`, extensions), and Stop and the run limits must work inside the app's own process. Steps 2.13a–2.13l, each with its own plan, built by agents and committed on the branch `2.13-sqlite`. Upload and download of a private copy come later. Spec: [specs/sqlite.md](specs/sqlite.md). Steps: 2.13a (connect and tree), 2.13b (run scripts), 2.13c (errors, messages, editor), 2.13d (sample files in Compose), 2.13e (scripts from the tree), 2.13f (autocomplete and the assistant), 2.13g (ER diagram), 2.13h (plan viewer), 2.13i (writing, Edit Data), 2.13j (Import CSV), 2.13k (copying tables), 2.13l (docs). All of it is built. Demo guests don't get SQLite: a query runs inside the app and can disturb it for everyone (see "Later ideas"). |
| **2.15** MongoDB | L | The first database without SQL, with FerretDB as the open-source server for the sample and the demo: browse collections, run mongosh's commands (reading and writing), read documents in the grid. It uses the providers' shared contract, widened where documents need it. Steps 2.15a–2.15h, each with its own plan, built by agents and committed on the branch `2.15-mongodb`. Spec: [specs/mongodb.md](specs/mongodb.md). **Done:** connect and tree, a reader of our own for mongosh's commands, reading and writing, errors and the editor's language, scripts from the tree, autocomplete and the assistant, the FerretDB sample in Compose and in the public demo (read-only). Left for later ([the list](specs/mongodb.md#later)): changing documents in a grid, a document view, the plan viewer and server activity, importing a file into a collection, `mongodb+srv` and replica sets, and a check of the server's bytes, without which MongoDB stays refused where strangers may name a server (`Public` mode). |
| **2.17** Excel import and export | S–M | Import Excel… next to Import CSV…: one sheet or named table of an `.xlsx` file, then the same preview, suggested column types, column mapping and Open as script as for a CSV file. The workbook is read in the browser, and the chosen sheet is uploaded as CSV text, so the server never unpacks a file. In the result grid, download as `.xlsx` next to CSV and JSON. Builds on 2.7. Built. Plan: [plans/2.17-excel.md](plans/2.17-excel.md). |
| **2.19** AI explains a query plan | S–M | Ask AI in the plan viewer: the AI assistant names the expensive step and what could help, such as an index or another way to write the query. It gets the query, the plan as a short text and the names, columns and existing indexes of its tables; the dialog shows what is sent, and values that the query doesn't have are replaced by `?`, so never rows. One question, one answer; suggested SQL opens in a new tab and nothing runs by itself. Demo guests can use it within their normal allowance. 2.19a backend, 2.19b UI. Built. Plan: [plans/2.19-explain-plan-with-ai.md](plans/2.19-explain-plan-with-ai.md). |

Next: nothing is chosen yet. Copying several tables (2.14), copying between SQL and MongoDB (2.16) and comparing the rows of two tables (2.18) wait in "Later ideas".

The website's video is not retaken for one feature: its next take waits until there are many new ones to show. It then demonstrates something with Excel, and shows SQLite and MySQL shortly (MariaDB is in it already).

## Phase 3: Team edition

Depending on demand.

| Feature | Size | Notes |
|---|---|---|
| Extension points for a separate edition | M | Places where modules from another repository can add handlers around a use case, endpoints, pages and menu items, put together when the image is built, never loaded into a running app. This project stays complete and open source, and knows nothing of the other. Built together with the first feature that needs it, the audit log. To be discussed. |
| Roles and permissions per connection | L | Including read-only users and read-only connections (moved here from 1.2). |
| Shared connections stored on the server | L | Connections currently live only in memory. Storing passwords permanently needs proper encryption and key management. |
| Audit log | M | Who ran which query, and when. |
| Single sign-on (OpenID Connect) | M | |
| Query approval for production, masking sensitive columns | L | |

## Later ideas

Noted, not planned: no date, and most of them not discussed in detail yet. Those that had a step number keep it.

| Idea | Size | Notes |
|---|---|---|
| **2.14** Copy several tables | L | Copy Tables… in a database's menu: pick tables from a list and copy them in one go to another database, of the same or another type. The tables are copied one after another as one job, each all or nothing by itself, and the result lists what was copied and what failed. Not available in the read-only live demo. **2.14a** (M): into new tables, with one review for all of them when the type differs. PostgreSQL's partitions aren't offered: their partitioned table brings all the rows. Plan: [plans/2.14a-copy-several-tables.md](plans/2.14a-copy-several-tables.md). 2.14a is built. **2.14b** (M): into existing tables, in the order that their foreign keys need, with a new mode Replace the rows, which asks before it deletes any. Plan: [plans/2.14b-copy-into-existing-tables.md](plans/2.14b-copy-into-existing-tables.md). 2.14b is built. **2.14c** (S–M): save a copy with its connections, tables and mode, without any password, and run it again by hand; needs 2.14b, because a second run finds the tables there. Not planned: running a saved copy on a schedule, which would mean storing database passwords for good (phase 3). This replaces the two-pane view planned before, which can still come later as another way to pick the tables. |
| Copying a partitioned table as a partitioned table | M | From PostgreSQL to PostgreSQL only, in Copy Table… and Copy Tables…. Today the copy is one ordinary table with all the rows. The new table would be split like the source, with the same partitions, made in one go with the rows, so that a failed copy leaves nothing behind. To settle: partitions that are partitioned themselves, a default partition, partitions in another schema, and names already taken in the target. Between database types it stays one ordinary table, since each has its own rules for partitions. |
| **Convert to… for demo guests** | S–M | The review and the script without Create, as for a table copy. It needs a line on definitions in the demo terms, with a new version, and an allowance of its own: a long conversion costs the free AI service several times what a question does. |
| **2.16** Copy between SQL and MongoDB | L | A collection into a table (columns suggested from a sample of its documents, nested parts kept as JSON, what doesn't fit shown for review before anything is written) and a table into a collection. Builds on the shared column types of 2.11. |
| **2.18** Compare the rows of two tables | L | Shows which rows are only in one table, only in the other, or different, also between two database types, for example after a copy. It only reads. Builds on the shared column types and values of 2.11. |
| DuckDB | L | An analytics database in one file, which also reads CSV and Parquet files. Close to SQLite (2.13): files from a set folder, inside the app's own process, with no way to other files. |
| SQLite in a process of its own | M–L | Today a SQLite query runs inside the app, where one written to use memory can make the app's own database fail for some seconds, and a single long step can't be stopped. In a separate process both would end with that process. Then the public demo could offer SQLite to its guests, with a read-only sample. |
| An Excel file as a database | L | Open an `.xlsx` file and query it with SQL, read-only: its sheets and named tables are loaded into a temporary SQLite database and shown as tables in the tree. Needs SQLite (2.13) and the upload of a private copy, since such a file is on the user's PC, not on the server. |
| Web APIs as connections (OData, GraphQL, OpenAPI) | L | Browse a web API's data like a database, read-only. Only if users ask for it, since API tools such as Postman cover much of it. One type at a time: OData first, because it describes its tables, columns and keys; then GraphQL; OpenAPI (REST) last, because it describes web addresses, not tables. All three need a connection form with a web address and a key, and strict address checks: a redirect or a "next page" link is checked or refused, and the key is never sent to another site. Not for the public demo's guests. |
| Oracle | L | Only if users ask for it. Its .NET driver comes under Oracle's own licence, not a permissive one, so it needs an exception to the licence rule. The free edition is too big for the demo server. |
| MCP server | M | Lets AI tools outside the app (such as Claude or an editor's assistant) look at the connected databases through it, by the open Model Context Protocol. Needs a sign-in for such tools, and a rule for what they may run: read-only at first. Not for the public demo's guests. |
| Redis | L | Browse keys and their values, and run its commands. A key-value store has no tables, so little of the grid, diagram and copy features fits. Valkey, its fork under the BSD licence, could be the sample. |
| Desktop app | M–L | The app as a normal program for Windows, macOS and Linux, for people without Docker. Needs installers, updates and signed files for each system. |

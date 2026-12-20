# MDBNavigator: notes for Claude Code

What the project is, its layout and settings: [README.md](README.md). Endpoints and the streaming contract: [docs/api.md](docs/api.md). Guardrails, rate limits, CAPTCHA, headers, remembered passwords: [docs/security.md](docs/security.md). What's planned: [docs/ROADMAP.md](docs/ROADMAP.md). Running the public demo on a server: [docs/hosting.md](docs/hosting.md). Sign-in design: [docs/specs/authentication.md](docs/specs/authentication.md). MS SQL Server support (2.8): [docs/specs/sql-server.md](docs/specs/sql-server.md). MySQL and MariaDB support (2.10): [docs/specs/mysql.md](docs/specs/mysql.md).

## Working rules

- **Never commit or push.** The owner commits. After each step, give a short summary, what was verified, and a commit message.
  One exception, decided 2026-12-14: the steps of 2.8 (MS SQL Server) are committed by the agents that build them, one commit per step, on the branch `2.8-sql-server` only (see the spec's "How the steps are built"). Never on `master`, never pushed; the owner reviews and merges.
  A second one, decided 2026-12-19: the steps of 2.10 (MySQL and MariaDB), in the same way, on the branch `2.10-mysql` only.
- **Discuss bigger changes first:** options, a recommendation, a short plan. That includes anything that changes how the app is deployed or configured. Small fixes can go straight in.
- Explain the *why* of non-obvious changes, in code comments and in the summary.
- Keep README.md, `docs/api.md`, `docs/security.md` and the spec in step with behavior changes, in the same change.

## Plans (Opus plans, Sonnet implements)

To keep cost down without lowering quality, bigger steps are planned by a stronger model (Opus) and built by a cheaper one (Sonnet), usually in a fresh session. The plan makes every design decision, so the implementer never has to.

- Save approved plans to `docs/plans/<step>-<topic>.md` (e.g. `0.2d-security-headers.md`).
- Plan sections, in order:
  1. **Goal**: one or two sentences, plus the roadmap step, and the README/spec sections it changes.
  2. **Decisions**: choices already made with the owner, and why.
  3. **Files**: every file to create, change or delete, by path, grouped backend / frontend / docs, in implementation order.
  4. **Patterns to copy**: an existing file to mirror for each new kind of file.
  5. **Contracts**: exact signatures, settings, routes and status codes, header values, migration names, doc text to add.
  6. **Edge cases & don'ts**: error cases, and things that look tempting but break the rules here.
  7. **Steps**: small numbered steps, each ending in a buildable state.
  8. **Verification**: exact commands and what output proves it works, following "Building and checking" below.
- Implementer: follow the plan. If something is missing, wrong, or would force a design decision, **stop and ask** instead of improvising. Finish with the usual summary, what was verified, and a commit message; never commit.

## Building and checking

- **The API is usually running from Visual Studio, which locks `bin/`.** Build into a scratch folder: `dotnet build src/MDBNavigator.API/MDBNavigator.API.csproj -o <scratch>/build`, and run the DLL from there on another port (e.g. `ASPNETCORE_URLS=http://localhost:5199`).
- **Backend tests:** `dotnet test tests/MDBNavigator.Providers.PostgreSQL.Tests -o <scratch>/tests`, `dotnet test tests/MDBNavigator.Providers.SqlServer.Tests -o <scratch>/sqlserver-tests` and `dotnet test tests/MDBNavigator.Providers.MySql.Tests -o <scratch>/mysql-tests` (xUnit, no Docker). `-o` for the same reason as the build.
- **API smoke tests:** `dotnet test tests/MDBNavigator.API.Tests -o <scratch>/api-tests` (xUnit, needs Docker running). They start their own PostgreSQL, SQL Server, MySQL and MariaDB containers (SQL Server's needs about 2 GB of memory, MySQL's and MariaDB's about 500 MB together; on a PC with 8 GB run them in two parts, `--filter "FullyQualifiedName!~MySql"` and `--filter "FullyQualifiedName~MySql"`) and a temporary SQLite file; they never use the owner's PostgreSQL or `src/MDBNavigator.API/data`. They must pass unchanged after every step of 0.7.
- **Architecture tests:** `dotnet test tests/MDBNavigator.Architecture.Tests -o <scratch>/arch-tests`. A new project or project reference must be added to the table in `ProjectReferenceTests.cs`, on purpose.
- **Domain tests:** `dotnet test tests/MDBNavigator.Domain.Tests -o <scratch>/domain-tests` (xUnit, no Docker): the entities' rules.
- **EF Core migrations:** three contexts share the SQLite file, so every command names one with `--context`. They need a build of the API; while VS runs it, generate them in a copy of the source and copy the files back. From `src/MDBNavigator.API`:
  accounts: `dotnet ef migrations add <Name> --context AccountsDbContext --project ../Modules/Accounts/MDBNavigator.Accounts --startup-project . --output-dir Persistence/Migrations/Sqlite`
  connections: `dotnet ef migrations add <Name> --context ConnectionsDbContext --project ../Modules/Connections/MDBNavigator.Connections.Infrastructure --startup-project . --output-dir Persistence/Migrations`
  workbench: `dotnet ef migrations add <Name> --context WorkbenchDbContext --project ../Modules/Workbench/MDBNavigator.Workbench.Infrastructure --startup-project . --output-dir Persistence/Migrations`
- **UI:** `npm run check` (type check plus lint with zero warnings), `npm test` (unit tests) and `npm run build` in `mdb-navigator-ui` before every commit.
- **Docker image:** `docker build -t mdbnavigator:local .` from the repository root (UI and API in one image, port 8080, data in `/app/data`). Test runs use a throwaway volume and another host port, never `src/MDBNavigator.API/data`.
- **Compose:** `docker compose up --build` starts the app (port 8080, this machine only) and `sample-db` (Pagila plus `demo.measurements`, a million rows). `--profile mssql` adds `sample-db-mssql` (SQL Server 2022 with Sakila plus `demo.measurements`, about 2 GB, port 1433 on 127.0.0.1) and its one-shot loader `sample-db-mssql-load`; commands without the profile leave those two alone, `down -v` included. For a test run use another project name and ports (`docker compose -p <name>` with `MDBNAV_PORT`, and `MDBNAV_MSSQL_PORT` with the profile), and `down -v` afterwards. A third `-f` file in the scratch folder that only sets other `image:` names (with the profile also for `sample-db-mssql` and `sample-db-mssql-load`, one name for both) keeps the test build from replacing the owner's `mdbnavigator:local` images.
- **Demo Compose:** `docker compose -p <name> -f docker-compose.yml -f compose.demo.yaml up -d --build` is the public demo's setup: `demo_reader` only, run limits, the database on an internal network, Caddy in front on ports 80 and 443. A test run sets `MDBNAV_PORT`, `MDBNAV_HTTP_PORT`, `MDBNAV_HTTPS_PORT` and `MDBNAV_PROXY_SUBNET` to free values, passes its own `--env-file`, and uses test names (e.g. `MDBNAV_DOMAIN=demo.example.test`, `MDBNAV_REDIRECT_DOMAINS="example.test www.example.test"`, reached with `curl --resolve`) with a copy of the real Caddyfile that adds `local_certs` to its global block, mounted over `/etc/caddy/Caddyfile` (an import can't work: global options must come first). See `docs/plans/0.5c-hosting.md`, Verification and "Changed after building". With `COMPOSE_PROFILES=mssql` and an `MDBNAV_DEMO_MSSQL_SA_PASSWORD` in that file it also starts SQL Server Express, locked down (the third `-f` file then names its two images too); see `docs/plans/2.8n-demo.md`, Verification. `down -v` afterwards.
- **CI:** `.github/workflows/ci.yml` runs the Release build, all backend tests, the UI's check, tests and build, and builds and starts the Docker images, on every push to `master` and every pull request. Keep it in step when a build or test command changes.
- **Accessibility scan:** `tools/a11y-scan` (axe-core plus keyboard checks) against the start-video stack: see its README. CI runs it in the image job; it must report no violations.
- **TLS check:** `bash tools/tls-check/check.sh <app image>` (Docker, openssl and curl): the encryption options with real certificates, PostgreSQL, SQL Server, MySQL and MariaDB servers with TLS, and the app image with and without a private authority in `/app/ca-certificates`. Eighteen lines, all `ok`; it removes what it makes. Use a throwaway image tag, never `mdbnavigator:local`. CI runs it in the image job: see its README.
- **Verify like the owner runs it:** Visual Studio's `https` profile (port 3001, HTTP 3002, Development, `ASPNETCORE_HTTPS_PORT` set), with the Vite dev server on 3000 proxying to 3002. A test run that differs from this can hide bugs.

## Databases

- **The owner's PostgreSQL is read-only for checks.** Connecting, listing and `select` are fine; never change data or schema. Credentials are in the UI's local, git-ignored `.env.development.local`, never in a tracked file.
- The app's own database is SQLite: `src/MDBNavigator.API/data/mdbnavigator.db` (git-ignored). Use a throwaway copy or path for tests.

## Backend structure

- **Modules** in `src/Modules/{Accounts,Connections,Workbench}`. Connections and Workbench are Clean Architecture with a project per layer: `.Domain` (entities and their limits), `.Application` (`<use case>/` folders, the interfaces Infrastructure implements, DTOs) and `.Infrastructure`; Connections also has `.Contracts`. Accounts is one project (Identity wiring). Workbench.Infrastructure has its own `WorkbenchDbContext` (table `saved_queries`), as Connections.Infrastructure has `ConnectionsDbContext`.
- **Entities keep their own rules:** private setters, changed only through their methods (`Create`, `Update`, …), which trim and check the values and throw `ArgumentException` on a broken rule. Validators still give the user the 400 first. Never add a public setter to make a handler simpler.
- Inside a module: Infrastructure → Application → Domain; Application also uses its `.Contracts` and the SharedKernel. Application names no ASP.NET Core, EF Core, SignalR or `IServiceProvider`; Domain uses no packages (Connections.Domain references `Providers.Abstractions`, for `ServerType`).
- **Between modules only `.Contracts`** (Workbench → Connections.Contracts). Nothing references Accounts. Never reach into another module's Domain, Application, Infrastructure or tables.
- Providers (`src/Providers`) reference only `Providers.Abstractions`.
- Each module registers itself (`AddConnectionsModule`, `AddWorkbenchModule`, `AddAppDatabase` + `AddAccounts`); `Program.cs` calls them and `AddHandlerDecorators()` once.
- Something every module needs goes into `src/Shared/MDBNavigator.SharedKernel`; something no module owns (rate limits, CAPTCHA, headers) stays in the API.

## Conventions

- **Licences:** permissive dependencies only (MIT, Apache-2.0, BSD, PostgreSQL), no commercial tiers. One exception, decided 2026-12-13: axe-core (MPL-2.0) as a development tool only, never bundled into the app or its image: in `tools/a11y-scan`, and as the dependency of the UI's dev dependency `eslint-plugin-jsx-a11y`. A second one, decided 2026-12-14: SQL Server's Docker image (free Developer and Express editions, not open source) for tests, CI and Compose (the public demo's included: Express, decided 2026-12-15), never in the app's image; the NuGet packages for it stay permissive (`Microsoft.Data.SqlClient`, `Testcontainers.MsSql`, both MIT). A third one, decided 2026-12-19: the MySQL and MariaDB Docker images (GPL) for tests, CI and the sample databases, never in the app's image; the NuGet packages stay permissive (`MySqlConnector`, `Testcontainers.MySql`, `Testcontainers.MariaDb`, all MIT). SqlClient's native network library for Windows (`Microsoft.Data.SqlClient.SNI.runtime`, under Microsoft's own licence) is excluded from every build; SqlClient uses its managed network code. react-router stays on 7 until React is at 19.2.7 or later.
- **Gatehouse.Accounts** (the owner's [NuGet package](https://www.nuget.org/packages/Gatehouse.Accounts), source in a separate repository, checked out next to this one as `../Gatehouse`, read only from here) does provider sign-in and sends Identity's account emails. If it is wrong or missing something, stop and say so: a fix is a new package version, never a local copy or a workaround.
- **No MediatR:** a use case is a command or query with one handler (`ICommandHandler`, `IQueryHandler` from `MDBNavigator.SharedKernel`). Controllers take the handler as a `[FromServices]` action parameter; there is no dispatcher. Logging and validation are decorators, added once in `Program.cs`.
- **Values kept in sync across server and UI:** `JsonCellValue.cs`, `SqlServerCellValue.cs` and `MySqlCellValue.cs` ↔ `cellValue.ts`, `DbTypeCategory.cs` ↔ `dbTypeCategory.ts`, `DatabaseFeature.cs` ↔ `databaseFeature.ts` (the feature names), `EncryptionMode.cs` and `ConnectionEncryption.cs` ↔ `encryption.ts` (the mode names, which choices check the certificate, which choice is weaker than another, the certificate name's length and characters; the options per server type are in `sqlDialect.ts`), `PasswordMinLength` ↔ `PASSWORD_MIN_LENGTH`, `SavedConnectionLimits.cs` ↔ `savedConnectionLimits.ts` (`MaxPerUser`, `NameMaxLength`), `SavedQueryLimits.cs` ↔ `savedQueryLimits.ts` (`NameMaxLength`, `TextMaxLength`), `TableDataLimits.cs` ↔ `tableDataLimits.ts` (`MaxRows`, `MaxChanges`, `MaxValueChars`, `MaxFilterLength`), `TableCopyLimits.cs` ↔ `tableCopyLimits.ts` and `sqlDialect.ts` (`NameMaxLengthOf`: the longest table name, 63 for PostgreSQL and 128 for SQL Server), `CsvImportLimits.cs` ↔ `csvImportLimits.ts` (`MaxFileBytes`, `SampleBytes`, `MaxColumns`; the name limit as for a table copy), `AssistantLimits.cs` ↔ `assistantLimits.ts` (`QuestionMaxLength`, `SqlMaxLength`, `ErrorMaxLength`), `DemoContact.MessageMaxLength` ↔ `DEMO_CONTACT_MESSAGE_MAX_LENGTH` (`demoContactLimits.ts`), and `DemoTerms.Version` ↔ `DEMO_TERMS_VERSION` (`demoTermsVersion.ts`; change both with the terms text in `DemoTerms.tsx`).
- Match the surrounding code: block-scoped namespaces and constructor fields in the C# projects, comments that explain why, plain English.
- No personal data in logs (no emails, no values from tables: a database's error message can quote them), no secrets in `appsettings*.json` (use user secrets or environment variables).
- **Packages and warnings:** NuGet versions only in `Directory.Packages.props`; a `.csproj` has `<PackageReference Include="X" />` without a version. A Release build treats warnings as errors.

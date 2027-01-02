# mdb-navigator-ui

The MDBNavigator web client: React 19, TypeScript and Vite. For the overall project, see the [root README](../README.md); for the API and the streaming contract, [docs/api.md](../docs/api.md).

## Getting started

Prerequisites: Node.js 20 or later, and the API running from its `https` launch profile (see the root README).

```sh
npm ci
cp .env.development.local.example .env.development.local   # optional: pre-fills the connect dialog
npm run dev
```

The dev server runs on http://localhost:3000 with a fixed port. It proxies `/api` and `/batchCommandResult` (WebSockets included) to the API's HTTP port, `http://localhost:3002`, so the browser talks to one origin, exactly as in production, where the API serves the built UI. That is what lets the HttpOnly sign-in cookie work without any CORS setup. To point the proxy elsewhere, set `API_PROXY_TARGET`. `npm run dev` listens on all network interfaces (`--host 0.0.0.0`), so other machines on your network can open the page too.

**First run:** create an account on the sign-in page. Development sends no real email (`Email:Delivery = Log`): the confirmation link appears in the API's output (Visual Studio's Output window, or the console).

## Scripts

| Script | What it does |
|---|---|
| `npm run dev` | Vite dev server with hot reload. |
| `npm run build` | Type check (`tsc -b`), then a production build into `dist/`. |
| `npm run check` | Type check plus ESLint with `--max-warnings 0`. Run it, `npm test` and `npm run build` before committing. |
| `npm test` | Unit tests (Vitest), once. Test files sit next to the code as `*.test.ts`. |
| `npm run lint` / `npm run lint:fix` | ESLint only, or with auto-fix. |
| `npm run typecheck` | `tsc -b` only. |
| `npm run preview` | Serves `dist/` on port 3000. |

## Environment variables

Vite reads `.env.development` for `npm run dev` and `.env.production` for `npm run build`. A `.local` variant of either file overrides it and is git-ignored.

| Variable | Used in | Meaning |
|---|---|---|
| `VITE_API_URL` | all builds | Base URL of the REST API, including `/api`. `/api` in development and production (same origin). |
| `VITE_SIGNALR_URL` | all builds | Origin of the SignalR hub; `/batchCommandResult` is appended. Empty in development and production, meaning the same origin. |
| `VITE_DEV_DB_SERVER`, `VITE_DEV_DB_PORT`, `VITE_DEV_DB_USER`, `VITE_DEV_DB_PASSWORD` | `npm run dev` only | Defaults for the connect dialog. Put them in `.env.development.local`. They are read only when `import.meta.env.DEV` is true, so production builds never contain them. |
| `API_PROXY_TARGET` | dev server only | Where the dev proxy sends API calls. Default `http://localhost:3002`. Not a `VITE_` variable, so it never reaches the browser bundle. |

The UI must be served from the API's origin: the sign-in cookie is `SameSite=Lax` and the API has no CORS policy. In production the API serves the built UI from its `wwwroot`.

New variables must also be declared in `src/vite-env.d.ts`.

## Source layout

| Folder | Contents |
|---|---|
| `src/Root.tsx` | The routes: the sign-in pages, or the workspace (`App.tsx`) at `/`. |
| `src/features` | Screens: sign-in pages (`auth/`), the CAPTCHA (`captcha/`), connect dialog with the saved connections list (`connect/`), schema tree view with context menus, SQL editor with result view and status bar (`databaseCommand/`, in parts: `editor/`, `queryBar/`, `results/` and `completion/`). |
| `src/contexts` | App state: one React context per area. `auth/` holds who is signed in, `theme/` light or dark; the others (server connections, database schema, query tabs, command execution) use reducers. |
| `src/services` | `apiAgent.ts`: axios setup, the tab `id` header, error toasts, the session-ended handling, and all REST calls. `authApi.ts`: the sign-in calls, on their own axios instance without toasts. `commandResultHub.ts`: the single SignalR connection and its status. |
| `src/models` | Types for what the API sends and receives. |
| `src/ui` | Reusable components with no app knowledge: `DataGrid`, `TreeView`, tabs, sidebars and splitters, modal, context menu, dropdown menu, and the form controls in `common/` (text field, select, checkbox, button, notice): one look in two sizes, `md` in the workspace and `lg` on the sign-in pages (`controlStyles.ts`). |
| `src/layout` | Top bar with the theme switch and the user menu, nav bar (the connections tree) and main bar (query tabs). |
| `src/common/sharedHooks`, `src/utils` | Shared hooks and helpers, such as the per-tab id in `localSessionStorage.ts` and error message extraction. |

## Sign-in in the UI

- On start, `AuthContextProvider` asks for `/api/auth/settings` (mode, sign-up, providers, email, CAPTCHA) and `/api/auth/me`. With `Auth:Mode = None` there are no sign-in pages, and the top bar says "Local mode".
- The workspace is mounted once someone signs in and then stays mounted, only hidden while another page shows. When the session ends, an API call gets 401, `apiAgent` tells the auth context, and the sign-in page appears. If the same user signs in again, every tab, query and result is still there. A different user, or Log out, reloads the page, so nothing of one user's workspace reaches another.
- Provider sign-in is a plain link to `/api/auth/external/{provider}`; the browser goes to the provider and comes back.
- The top bar sits above dialogs, so Log out stays reachable while the mandatory connect dialog is open.
- `features/captcha/Captcha.tsx` shows the CAPTCHA the server asks for: on the register page always, in the connect dialog after the server answered `428`. Turnstile's script is loaded from Cloudflare when the widget first shows. ALTCHA (the `altcha` package, pinned) is a separate chunk loaded only on servers that use it, with its proof-of-work worker bundled as our own file rather than a `blob:` URL. A token works once, so both places remount the widget after every attempt.

## How a query runs in the UI

1. `useDatabaseCommandContext().executeDatabaseSQLCommand` generates a new `executionId`, which marks the tab as executing. It waits until the SignalR hub is connected, then posts the query. The server answers `202` right away. The tab also keeps what it sent and where that text started in the editor (`source`).
2. `BatchCommandResult` messages go into `batchBuffer`. The buffer dispatches them to `DatabaseCommandReducer` in groups at most every 150 ms, so a large result causes a few renders per second rather than one per batch. `StatementStarted` messages (one before each statement of a script) go through the same buffer, which keeps only the latest per run: a script with thousands of statements doesn't cause thousands of renders. The status bar shows the running statement (`features/databaseCommand/results/runStatus.ts`, pure functions with unit tests).
3. The reducer appends a batch only to the tab whose current `executionId` matches it. Late batches from a cancelled or replaced run are ignored.
4. `CommandFinished` first flushes the buffer, then sets the tab's status (`Completed`, `Failed` or `Cancelled`) and the stats shown in the status bar: row count, records affected and elapsed time. Whether a result stopped at the server's row limit comes with that result's last batch (`truncated`) and shows on its tab.
5. A failed run can carry `errorOffset`, the place the database reported, as an index into the sent text. `features/databaseCommand/editor/errorLocation.ts` (pure functions with unit tests) turns it into a line, a column and the text to mark. The editor marks it with a decoration that moves with the text until the next run, and the Error tab shows the line with a Go to error button. Text edited while the query ran gets no mark.
6. If the hub disconnects or starts reconnecting, running tabs are marked failed, because batches sent in the meantime are lost.

A tab's target (`QueryTarget`: connection, database, server name, color) lives in `MainBar` next to the tab's query, and the query bar's menus (`QueryTargetPicker`) change it. A run sends the target's connection and database. The tab's query object never changes, so the editor keeps its text. Each run records where it went (`ranOn`). The status bar compares that with the current target, and results are freed when the server they came from is disconnected.

`DataGrid` virtualizes rows and columns with `@tanstack/react-virtual`, and `formatCell` turns each `CellValue` into display text. Column widths are measured once from the first rows and can be dragged afterwards (`ui/dataGrid/columnWidths.ts`). `CellViewer` shows one value in full; `cellViewerText.ts` indents JSON without parsing its numbers, so nothing is rounded. Sorting and filtering never copy rows: `ui/dataGrid/rowView.ts` builds a list of row indexes (a view), the feature component owns it, and the grid, the copy and (in 1.3d) the export all read rows through it. Values compare by their column's `category`. Both are switched on once the rows have stopped arriving. The grid keeps a selection (`ui/dataGrid/selection.ts`: one rectangle between an anchor and a focus cell) and hands the copied text to its caller, which owns the clipboard. Its logic lives in pure modules with unit tests (`selection.ts`, `clipboardText.ts`, `gridGeometry.ts`, `cellViewerText.ts`, `rowView.ts`). Query tabs stay mounted when hidden, so switching tabs keeps the editor and results as they were. Each result set has its own tab and keeps its own filter, sort and column widths; hidden results stay mounted. `features/databaseCommand/results/resultExport.ts` writes the rows in view as CSV or JSON (pure functions with unit tests), `ResultCsvView` shows the CSV in a read-only Monaco editor, and `utils/download.ts` saves a file from the browser.

## Conventions

- **`CellValue` has server counterparts.** `src/models/databaseCommand/result/cellValue.ts` describes exactly what `src/Providers/MDBNavigator.Providers.PostgreSQL/Queries/JsonCellValue.cs`, `src/Providers/MDBNavigator.Providers.SqlServer/Queries/SqlServerCellValue.cs`, `src/Providers/MDBNavigator.Providers.MySql/Queries/MySqlCellValue.cs`, `src/Providers/MDBNavigator.Providers.Sqlite/Queries/SqliteCellValue.cs`, `src/Providers/MDBNavigator.Providers.MongoDb/Queries/MongoCellValue.cs` and `src/Providers/MDBNavigator.Providers.Oracle/Queries/OracleCellValue.cs` produce. A new shape on any side must be added to the type.
- **`DbTypeCategory` has a server counterpart.** `src/models/databaseCommand/result/dbTypeCategory.ts` lists the values of `src/Providers/MDBNavigator.Providers.Abstractions/Queries/DbTypeCategory.cs`. Grid behavior (sorting, formatting) reads a column's `category` only, never its `dataTypeName`.
- **Lint is type-aware and strict.** `eslint.config.js` uses typescript-eslint's type-checked rules, and any warning fails `npm run check`.
- **Monaco is bundled locally, not loaded from a CDN.** `vite.config.ts` points the bare `monaco-editor` import at the editor core. This keeps Monaco's basic languages, including a second competing `pgsql`, out of the bundle. The one basic language the app does use, `sql` (its keywords are T-SQL's), is imported by itself in `monacoSetup.ts` for SQL Server tabs (`models/connect/sqlDialect.ts`); it has no worker and checks nothing. Its completion is the app's own (`completion/tsql/tsqlCompletionProvider.ts`, with a small reader of T-SQL instead of a parser), registered as `exclusive`, so that Monaco doesn't offer the words of the open tabs there. Its list is made again at every letter, because Monaco ranks by the case of the typed letters before it looks at the order the app gives (`inTypedOrder` in `tsqlSuggestions.ts`; the tests rank with Monaco's own code, `editorOrder.testing.ts`). PostgreSQL's list is not made again: each time would wait for the parser, and Enter would meanwhile take an item of the old list. There, `postgresOrder.ts` puts the object a plain name means before others with the same name (`public.film` before `archive.film`), also when it is typed in capitals. The import needs its `.js` ending, or TypeScript doesn't find its typings. `src/features/databaseCommand/editor/monacoSetup.ts` registers the PostgreSQL language from `monaco-sql-languages`. That package still calls `editor.createWebWorker` with the options Monaco used before 0.53, so `monacoSetup.ts` routes those calls through Monaco's own adapter (`monaco-editor/esm/vs/common/workers.js`). Without it the pgsql worker never starts, and syntax checking and keyword completion fail with "Missing requestHandler or method: doValidation". Check this again when upgrading either package. MySQL tabs use the package's `mysql` language with its colours corrected (`mysqlLanguage.ts`: escaped quotes, `5--1`, executable comments, `DELIMITER`) and its worker (2.3 MB, a file of its own, loaded when a MySQL tab first needs it: for a list, or for Ctrl+hover on a name, which is go to definition). The worker parses the text as `completion/mysql/mysqlText.ts` gives it (`parserText`: `DELIMITER` lines blanked and their separator made a `;`, a backtick still open blanked, every position kept), and `completion/mysql/mysqlCompletionService.ts` makes the list, with the same `completionItems.ts` as PostgreSQL's and fallbacks where the parser says nothing (`CALL`, an `INSERT`'s columns). Names get backticks where either server needs them, and procedures and functions also when they are named like a keyword, which a call needs (`completion/mysql/mysqlWords.ts`); a typed backtick is closed at once. SQLite tabs use a language of the app's own, `sqlite` (`sqliteLanguage.ts`, loaded with the first such tab): no package has one. Colours, comment toggling and closing quotes, no worker. SQLite tabs have a language of the app's own (`sqliteLanguage.ts`) and a reader like the one for T-SQL (`completion/sqlite/sqliteContext.ts`). The two readers share how a text is cut into words (`completion/tokens.ts`), how the name at the cursor is read (`completion/textAtCursor.ts`) and what hands the list to Monaco (`completion/completionProvider.ts`); what the words mean is each one's own. In the same way PostgreSQL and MySQL share how a statement's tables are found in text the parser can't read yet (`completion/tableScan.ts`), each with its own patterns. SQLite's keywords, types and functions are in `completion/sqlite/sqliteWords.ts`, for the colours and the list; the server's `SqliteWordsTests` compares them with the SQLite library, so after an update of `Microsoft.Data.Sqlite` it says which words to add. Oracle's language is the app's own too (`editor/oracleLanguage.ts`); until its completion comes (2.21f) an `exclusive` provider without suggestions keeps Monaco from offering the words of the open tabs.
- **Object names are query parameters.** Database, schema and table names go in `params` and are never put in the URL path, so names containing `/`, `?` or `#` are safe. Connection ids in the path go through `encodeURIComponent`.
- **Colors come from theme tokens.** `src/index.css` defines each color once per theme (`:root` and `:root.dark`) and maps it to Tailwind names (`bg-canvas`, `text-fg`, `border-line`, ...). Use those, not palette classes like `stone-700` and not `dark:` variants, so both themes stay right. Server colors (`src/utils/connectionColor.ts`) are inline styles.
- **Font stacks are in two places.** `--font-sans` and `--font-mono` in `src/index.css` must match `SANS_FONT` and `MONO_FONT` in `src/utils/fonts.ts`: the result grid measures column widths with the latter.
- **A feature folder is split by topic, not by kind of file.** `features/databaseCommand` has `editor/`, `queryBar/`, `results/` and `completion/`. A new file goes into the part it belongs to, and its test sits next to it. A feature has no `components/`, `hooks/` or `utils/` folders, and no `index.ts` that exports the others.

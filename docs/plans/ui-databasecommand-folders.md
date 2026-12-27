# UI: `features/databaseCommand` in parts

## 1. Goal

`mdb-navigator-ui/src/features/databaseCommand` has 36 files at its top level, about three topics: the editor, the query bar, and the results. Move 33 of them into three subfolders, `editor/`, `queryBar/` and `results/`, so that a file is found by its topic. Nothing else changes: no file's content except the paths of its imports, no behavior, no file name.

No roadmap step. It changes four paths and one table row, and adds one convention, in `mdb-navigator-ui/README.md`.

## 2. Decisions

Made with the owner on 2026-12-27:

- **Only `databaseCommand` is split.** The other feature folders (`excel`, `databaseTreeView`, `demo`, `connect`, …) each hold one topic and stay as they are.
- **Three subfolders, named by topic:** `editor/`, `queryBar/`, `results/`. Not by kind of file (`components/`, `hooks/`, `utils/`).
- **`contexts/` and `models/` stay where they are.** Pulling them into the feature folders would change several hundred imports for little gain.
- **Tests stay next to their source.** The Explorer folds them under it (`.vscode/settings.json`, already added).

Made while planning (mine, for the owner to confirm with the plan):

- **`completion/` does not move.** It is already a folder by topic. Two server tests read files in it by path (`tests/MDBNavigator.Providers.Sqlite.Tests/SqliteWordsTests.cs` line 13, `tests/MDBNavigator.Providers.MongoDb.Tests/MongoWordsTests.cs` line 10), and it has 57 files, whose imports of the rest of `src` would all change.
- **Three files stay at the top:** `DatabaseCommandAndResult.tsx` (the pane, which puts the parts together), `DatabaseCommandStatusBar.tsx` (the pane's bar: it shows the target, the hub's state and the run's outcome, so it belongs to no single part) and `NoQueryOpen.tsx` (what shows instead of the pane).
- **`errorLocation.ts` goes to `editor/`:** it turns a place in the sent text into the editor's line and column. `results/` imports it from there.
- **`mysqlFeatures.test.ts` goes to `queryBar/`:** it tests `queryBarActions` (and the tree's menu) for MySQL.
- **No `index.ts` files and no path alias.** Imports stay relative, as everywhere in the UI.

## 3. Files

All paths below are under `mdb-navigator-ui/src/features/databaseCommand/` unless they start with `mdb-navigator-ui/`.

### Moved to `editor/` (10)

`DatabaseCommand.tsx`, `monacoSetup.ts`, `mongoLanguage.ts`, `mongoLanguage.test.ts`, `mysqlLanguage.ts`, `mysqlLanguage.test.ts`, `sqliteLanguage.ts`, `sqliteLanguage.test.ts`, `errorLocation.ts`, `errorLocation.test.ts`

### Moved to `queryBar/` (7)

`AnalyzeConfirm.tsx`, `QueryTargetPicker.tsx`, `queryBarActions.ts`, `queryBarActions.test.ts`, `queryTargets.ts`, `queryTargets.test.ts`, `mysqlFeatures.test.ts`

### Moved to `results/` (16)

`DatabaseCommandResultView.tsx`, `DatabaseCommandSingleResultView.tsx`, `MessagesView.tsx`, `ResultCsvView.tsx`, `ResultError.tsx`, `ResultPlaceholder.tsx`, `ResultTabs.tsx`, `ResultToolbar.tsx`, `resultExport.ts`, `resultExport.test.ts`, `resultXlsx.ts`, `resultXlsx.test.ts`, `runMessages.ts`, `runMessages.test.ts`, `runStatus.ts`, `runStatus.test.ts`

### Not moved, imports changed (3)

`DatabaseCommandAndResult.tsx`, `DatabaseCommandStatusBar.tsx`, `NoQueryOpen.tsx`

### Not moved, not changed

`completion/` and everything in it.

### Outside the folder, one import each changed (10)

- `mdb-navigator-ui/src/common/sharedHooks/useOpenQueryText.ts`
- `mdb-navigator-ui/src/contexts/commandQuery/CommandQueryActionType.tsx`
- `mdb-navigator-ui/src/contexts/commandQuery/CommandQueryReducer.tsx`
- `mdb-navigator-ui/src/features/connect/connectionFeatures.ts`
- `mdb-navigator-ui/src/features/queryHistory/historyText.ts`
- `mdb-navigator-ui/src/features/queryHistory/useRecordRun.ts`
- `mdb-navigator-ui/src/features/queryPlan/QueryPlanView.tsx`
- `mdb-navigator-ui/src/features/serverActivity/ServerActivityView.tsx`
- `mdb-navigator-ui/src/features/tableCopy/CopyTableDialog.tsx`
- `mdb-navigator-ui/src/layout/MainBar.tsx`

### Docs

- `mdb-navigator-ui/README.md`

No backend file, no config file (`vite.config.ts`, `vitest`, `eslint.config.js`, `tsconfig*.json` name none of these paths), no file in `tools/`.

## 4. Patterns to copy

`completion/` is the model: a subfolder named by its topic, tests next to their source, relative imports, no `index.ts`.

## 5. Contracts

### Imports: 119 changed, in four groups

A script that resolved every import in `src` counted them; the numbers are for checking, at the end.

**A. In the 33 moved files, to the rest of `src`: one level deeper (85).** Mechanical:

| Before | After |
|---|---|
| `'../../<folder>/…'` where `<folder>` is `models`, `ui`, `contexts`, `utils`, `services`, `types` | `'../../../<folder>/…'` |
| `'../<feature>/…'` where `<feature>` is another feature (`connect`, `queryPlan`, `savedQueries`, `assistant`, `excel`, `databaseTreeView`) | `'../../<feature>/…'` |

**B. In the moved files, to another file of `databaseCommand` (18).** An import of a file that moved to the same subfolder (`'./x'`) stays as it is. These change:

| File (new place) | Before | After |
|---|---|---|
| `editor/DatabaseCommand.tsx` | `./AnalyzeConfirm` | `../queryBar/AnalyzeConfirm` |
| | `./QueryTargetPicker` | `../queryBar/QueryTargetPicker` |
| | `./queryBarActions` | `../queryBar/queryBarActions` |
| | `./runStatus` | `../results/runStatus` |
| | `./completion/completionSchemaCache` | `../completion/completionSchemaCache` |
| | `./completion/editorTargets` | `../completion/editorTargets` |
| `editor/monacoSetup.ts` | `./completion/completionService` | `../completion/completionService` |
| | `./completion/mongodb/mongoCompletionProvider` | `../completion/mongodb/mongoCompletionProvider` |
| | `./completion/mysql/mysqlCompletionService` | `../completion/mysql/mysqlCompletionService` |
| | `./completion/mysql/mysqlText` | `../completion/mysql/mysqlText` |
| | `./completion/sqlite/sqliteCompletionProvider` | `../completion/sqlite/sqliteCompletionProvider` |
| | `./completion/tsql/tsqlCompletionProvider` | `../completion/tsql/tsqlCompletionProvider` |
| `editor/mongoLanguage.ts` | `./completion/mongodb/mongoWords` | `../completion/mongodb/mongoWords` |
| `editor/mongoLanguage.test.ts` | `./completion/mongodb/mongoWords` | `../completion/mongodb/mongoWords` |
| `editor/sqliteLanguage.ts` | `./completion/sqlite/sqliteWords` | `../completion/sqlite/sqliteWords` |
| `results/DatabaseCommandResultView.tsx` | `./errorLocation` | `../editor/errorLocation` |
| `results/ResultError.tsx` | `./errorLocation` | `../editor/errorLocation` |
| `results/ResultCsvView.tsx` | `./monacoSetup` | `../editor/monacoSetup` |

**C. In the three files that stay (6).**

| File | Before | After |
|---|---|---|
| `DatabaseCommandAndResult.tsx` | `./DatabaseCommand` | `./editor/DatabaseCommand` |
| | `./DatabaseCommandResultView` | `./results/DatabaseCommandResultView` |
| | `./queryTargets` | `./queryBar/queryTargets` |
| | `./runStatus` | `./results/runStatus` |
| `DatabaseCommandStatusBar.tsx` | `./runStatus` | `./results/runStatus` |
| `NoQueryOpen.tsx` | `./queryTargets` | `./queryBar/queryTargets` |

`./DatabaseCommandStatusBar` in `DatabaseCommandAndResult.tsx` stays.

**D. Outside the folder (10).** Paths under `mdb-navigator-ui/src/`:

| File | Before | After |
|---|---|---|
| `common/sharedHooks/useOpenQueryText.ts` | `../../features/databaseCommand/queryTargets` | `../../features/databaseCommand/queryBar/queryTargets` |
| `contexts/commandQuery/CommandQueryActionType.tsx` | `../../features/databaseCommand/queryTargets` | `../../features/databaseCommand/queryBar/queryTargets` |
| `contexts/commandQuery/CommandQueryReducer.tsx` | `../../features/databaseCommand/queryTargets` | `../../features/databaseCommand/queryBar/queryTargets` |
| `features/connect/connectionFeatures.ts` | `../databaseCommand/queryTargets` | `../databaseCommand/queryBar/queryTargets` |
| `features/queryHistory/historyText.ts` | `../databaseCommand/runStatus` | `../databaseCommand/results/runStatus` |
| `features/queryHistory/useRecordRun.ts` | `../databaseCommand/queryTargets` | `../databaseCommand/queryBar/queryTargets` |
| `features/queryPlan/QueryPlanView.tsx` | `../databaseCommand/ResultCsvView` | `../databaseCommand/results/ResultCsvView` |
| `features/serverActivity/ServerActivityView.tsx` | `../databaseCommand/queryTargets` | `../databaseCommand/queryBar/queryTargets` |
| `features/tableCopy/CopyTableDialog.tsx` | `../databaseCommand/queryTargets` | `../databaseCommand/queryBar/queryTargets` |
| `layout/MainBar.tsx` | `../features/databaseCommand/queryTargets` | `../features/databaseCommand/queryBar/queryTargets` |

Imports of `…/databaseCommand/completion/…`, `…/databaseCommand/DatabaseCommandAndResult` and `…/databaseCommand/NoQueryOpen` from outside stay as they are.

### `mdb-navigator-ui/README.md`

1. In the table under "Source layout", the row of `src/features`: replace the end of its text

   `SQL editor with result view and status bar. |`

   with

   ``SQL editor with result view and status bar (`databaseCommand/`, in parts: `editor/`, `queryBar/`, `results/` and `completion/`). |``

2. Under "How a query runs in the UI", step 2: `features/databaseCommand/runStatus.ts` becomes `features/databaseCommand/results/runStatus.ts`.

3. The same list, step 5: `features/databaseCommand/errorLocation.ts` becomes `features/databaseCommand/editor/errorLocation.ts`.

4. The paragraph on `DataGrid` in the same section: `features/databaseCommand/resultExport.ts` becomes `features/databaseCommand/results/resultExport.ts`.

5. Under "Conventions", the bullet "Monaco is bundled locally": `src/features/databaseCommand/monacoSetup.ts` becomes `src/features/databaseCommand/editor/monacoSetup.ts`.

6. Under "Conventions", a new bullet, after the last one ("Font stacks are in two places."):

   ``- **A feature folder is split by topic, not by kind of file.** `features/databaseCommand` has `editor/`, `queryBar/`, `results/` and `completion/`. A new file goes into the part it belongs to, and its test sits next to it. A feature has no `components/`, `hooks/` or `utils/` folders, and no `index.ts` that exports the others.``

## 6. Edge cases & don'ts

- **Only import paths change inside a file.** No reformatting, no reordering of imports, no other edit, also where something looks wrong. Keep each line's quotes (some files use `"`, some `'`) and semicolons as they are.
- **Move with plain `mv`, not `git mv`, and stage nothing:** another session may commit in the same working folder, and would take staged moves with it. Git still sees renames once the owner adds the files. Never commit.
- **The lazy imports in `monacoSetup.ts` stay:** `import('./mysqlLanguage')`, `import('./sqliteLanguage')` and `import('./mongoLanguage')` (lines 120 to 146) point at files that move to the same folder.
- **Comments that name a file without its folder stay:** "see `monacoSetup.ts`", "`errorLocation.ts`", "`sqliteLanguage.ts`" and the like, in the source, in `CLAUDE.md` and in `docs/`. They are still right. So is `completion/tsql/tsqlCompletionProvider.ts` in `models/connect/sqlDialect.ts` and in the README.
- **Don't touch `completion/`,** `models/databaseCommand`, `contexts/databaseCommand`, or any other feature folder beyond the one import listed.
- **Don't add** an `index.ts`, a path alias in `tsconfig` or `vite.config.ts`, or a new file of any kind.
- **Old plans in `docs/plans/` name the old paths. Leave them:** they say what was true when they were written.
- **The owner has uncommitted work:** `docs/ROADMAP.md`, `docs/specs/copy-across-types.md`, `docs/plans/2.14a-copy-several-tables.md`. Leave it alone.
- **`/databaseCommand/…` in `services/apiAgent.ts` are the API's routes,** not file paths.
- If a file of section 3 is missing, or the folder has a file that section 3 doesn't name, stop and ask: the folder changed after this plan was written.

## 7. Steps

1. **Baseline.** In `mdb-navigator-ui`: `npm test`. Expected before the change: 108 test files, 1995 tests, all passed. Note the numbers if they differ.
2. **Move and repair.** Make the three folders, `mv` the 33 files of section 3, then change the imports of section 5 (groups A to D). `npm run typecheck` in `mdb-navigator-ui` ends without an error.
3. **README.** The six changes of section 5.
4. **Verification** (section 8).

## 8. Verification

In `mdb-navigator-ui`:

1. `npm run check`: no error and no warning.
2. `npm test`: the same number of test files and tests as in step 1, all passed.
3. `npm run build`: ends with Vite's list of built files, no error.

From the repository root:

4. `ls mdb-navigator-ui/src/features/databaseCommand`: exactly `DatabaseCommandAndResult.tsx`, `DatabaseCommandStatusBar.tsx`, `NoQueryOpen.tsx`, `completion`, `editor`, `queryBar`, `results`.
5. No old path is left:
   `grep -rnE "databaseCommand/(queryTargets|runStatus|resultExport|ResultCsvView|errorLocation|monacoSetup|DatabaseCommand['\"])" mdb-navigator-ui/src mdb-navigator-ui/README.md`
   prints nothing.
6. Only imports changed. The moves are not staged, so compare through a copy of the index, which leaves the real one alone:
   `cp .git/index <scratch>/index && export GIT_INDEX_FILE=<scratch>/index && git add -A mdb-navigator-ui/src`, and in the same shell call the two commands below. `git diff --cached HEAD -M --stat -- mdb-navigator-ui/src` lists 46 files: 33 renames (27 of them with changed lines) and the 13 files that stayed, with 119 insertions and 119 deletions in all. And
   `git diff --cached HEAD -M -- mdb-navigator-ui/src | grep -E "^[+-][^+-]" | grep -vE "from |import\(|^[+-]import "`
   prints nothing: every changed line is an import.
7. The server's tests that read the editor's word lists still find them (no Docker):
   `dotnet test tests/MDBNavigator.Providers.Sqlite.Tests -o <scratch>/sqlite-tests --filter "FullyQualifiedName~SqliteWordsTests"` and
   `dotnet test tests/MDBNavigator.Providers.MongoDb.Tests -o <scratch>/mongo-tests --filter "FullyQualifiedName~MongoWordsTests"`: all passed.

These can run at the same time, as separate calls: `npm run typecheck` and then `npm run build` (both use the type checker's build files); `npm run lint` (with the type check it is `npm run check`); `npm test`; and the two `dotnet test` commands, one after the other, because they build the same projects.

Finish with the usual summary, what was verified, and a commit message. Never commit.

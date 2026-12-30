# Accessibility scan

Scripts that walk the app's main screens in a headless browser and check them in two ways:
- **axe-core** runs on each screen (WCAG 2.0 to 2.2 A and AA, plus axe's best-practice rules). The Monaco editor is left out: it is Monaco's, with an accessibility mode of its own.
- **Keyboard checks** use no mouse for the paths that matter: the skip link, the tree and its menu, and the dialogs.

It exits with 1 when a screen has a violation or a check fails, and with 0 when everything is fine. CI runs it in the `image` job and keeps `out/` as an artifact.

The walk, in order (A = axe scan, K = keyboard check):

| Step | Checks |
|---|---|
| `/login`, `/register` | A |
| Sign in; the connect dialog opens by itself | A `connect-dialog`; K1 the focus is inside the dialog; K2 30 Tabs never leave the dialog or the top bar; A `connect-dialog-sqlite` (SQLite chosen, no fields; the scan answers `auth/settings` so that SQLite is offered) |
| Fill the dialog, Connect | none |
| The page top | K3 the first Tab focuses the skip link "Skip to the query area"; K4 the tree has the focus within 15 Tabs |
| The tree | K5 ArrowDown/ArrowRight reach the database `pagila`; Enter opens its menu on the first item; Escape closes it and the focus is on the tree again. A `workspace` |
| New Query for this database (Enter), a query, Ctrl+Enter | A `result-grid` |
| History | K6 the focus is inside the dialog; A `history-dialog`; Escape; K7 the focus is on the History button again |
| Explain | A `plan` |
| Ask AI in the plan, by keyboard | K16 the focus is on the plan's text; A `plan-assistant`; Explain the plan; A `plan-assistant-answer`; K17 Escape closes it and the focus is on the button again |
| Show diagram (from the tree's menu, by keyboard) | A `diagram` |
| The tabs' menu, pin, unpin, move (by keyboard) | K11 Shift+F10 opens the menu on Pin; K12 the pinned tab is first and has the focus; A `tabs-pinned`; K13 Ctrl+Shift+Right moves the tab and keeps the focus |
| Copy Table to Another Server…, one of another type, up to its review | K8 the focus is on the review's heading; K10 Tab from the heading goes to the table of columns; A `copy-review`; K9 Escape closes it and the focus is on the tree again |
| Copy Tables… (from the database's menu), two tables ticked, up to the review | A `copy-tables`; K18 the focus is on the review's heading; A `copy-tables-review` (the details of the first table open); K19 Escape closes it and the focus is on the tree again |
| Copy Tables… into existing tables of a server of the same type, two tables ticked, Replace the rows | A `copy-tables-replace`; the foreign key check refuses it, A `copy-tables-refused`; it allows it, K20 the focus is on the question's heading; A `copy-tables-confirm`; K21 Escape closes it, without confirming, and the focus is on the tree again |
| Copy Tables… again, Add the rows, up to the report | A `copy-tables-report` (both parts, Not done and Done) |
| Convert to… (from a view's menu), up to its review | A `convert-form` (a taken name, the warning of a long definition); K14 the focus is on the review's heading; A `convert-review`; K15 Escape closes it and the focus is on the tree again |
| Dark theme | A `diagram-dark`, A `workspace-dark`, A `plan-assistant-dark`, A `copy-review-dark`, A `copy-tables-dark`, A `copy-tables-review-dark`, A `convert-form-dark`, A `convert-review-dark` |

Each scan and check prints one line (`ok`, or the rule ids with their counts). `out/results.json` has every violation with up to 6 elements each and every check; a screenshot `out/<name>.png` is saved for each failed step. `out/` is git-ignored.

## What it needs

- Node, and Edge or Chrome (`A11Y_BROWSER_CHANNEL`, default `msedge`; CI uses `chrome`). No browser is downloaded.
- A running app with an account that can connect to a PostgreSQL database. Locally that is the stack of [tools/start-video](../start-video/README.md), whose defaults this scan uses.
- Ports 5199 and 55432 free. Nothing here touches the Compose stack, `src/MDBNavigator.API/data` or ports 3000–3002.

## Running it locally

```sh
cd ../start-video
npm install
npm run db:postgres # the PostgreSQL sample database on 127.0.0.1:55432 (npm run db starts SQL Server and MariaDB too)
npm run build-app   # the API and the production UI (builds the current working tree)
npm run api         # leave running (port 5199); the rest in a second terminal
npm run setup:postgres   # the throwaway account alex@example.com

cd ../a11y-scan
npm install
npm run scan
```

Afterwards: Ctrl+C the API, and `npm run db:down` in `../start-video`. The scan saves a connection named "Accessibility scan" in that throwaway account; a repeated run adds another, which does no harm.

All settings come from environment variables:

| Variable | Default |
|---|---|
| `A11Y_BASE_URL` | `http://localhost:5199` |
| `A11Y_EMAIL`, `A11Y_PASSWORD` | `alex@example.com`, `video-password-123` |
| `A11Y_DB_HOST`, `A11Y_DB_PORT` | `localhost`, `55432` |
| `A11Y_DB_NAME`, `A11Y_DB_USER`, `A11Y_DB_PASSWORD` | `pagila`, `demo_reader`, `demo-reader` |
| `A11Y_BROWSER_CHANNEL` | `msedge` |

## In CI

The `image` job of `.github/workflows/ci.yml` starts a second app container (`a11y-app`, port 8081, sign-up closed, one admin account) and the sample database (`sample-db`) on a Docker network of their own, then runs `npm ci` and `npm run scan` here with `A11Y_*` variables pointing at them and the runner's Google Chrome. When it fails, the `a11y-scan` artifact holds `results.json` and the screenshots.

## Licence

axe-core is MPL-2.0. It is allowed here as a development tool only, never as a dependency of the app and never shipped (decided 2026-12-13). Don't add it to `mdb-navigator-ui`.

## Things to know

- **Don't silence axe.** No disabled rules, and no excluded parts beyond the Monaco editor. A violation is fixed in the app.
- **The server of another type isn't real.** The reviews of a copy between two database types and of Convert to… need one, and a SQL Server only for these screens would cost CI minutes and 2 GB. The script answers its requests itself (`connectOtherServer`: connect, the databases, their names, the copy's review, that of several tables, and Convert to…'s `check` and `convert`), with every kind of remark and check in the reviews. When one of those answers changes in the API, change it there too.
- **A second made-up server, of the sample database's own type** (`connectSameServer`), is the target of Copy Tables… into existing tables: its schema has tables of the names that the walk ticks. The scan answers its names and the foreign key check (`POST tableCopy/batch/check`), and, for the report, the start of a copy that adds rows. The outcome is a `TableCopyBatchFinished` that the scan puts into the hub's socket, which otherwise passes through (`listenToHub`).
- **No copy of several tables is ever started.** A Replace deletes rows, so the script never passes `POST tableCopy/batch` on to a server: it answers the one it expects, which adds rows, and aborts and fails the run for any other. Keep it that way when the walk changes.
- **No AI service is asked.** The script adds `assistant` to the app's settings answer, so the menus have Convert to… and the plan has Ask AI, and answers `convert` and `POST assistant` itself.
- **What the script relies on:** if a step fails after a UI change, it is usually one of these:
  - a new query tab starts with template text (Ctrl+A, Delete first)
  - Monaco's suggestion list takes Enter (Escape first)
  - the tree is `[role=tree]` named "Connections", its nodes are `[role=treeitem]` named by `aria-labelledby`, and lazy loading fills a node's children a moment after ArrowRight
  - the first item of a database's menu is "New Query for this database"
- **Timing:** each keyboard check waits up to 3 s for the page to react, because React renders after the key.
- **Updating axe-core:** the version in `package.json` is exact. A new version can bring new rules; run the scan before committing the bump.

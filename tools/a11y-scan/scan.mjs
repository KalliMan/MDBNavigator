// Accessibility scan of the main screens: axe-core on each one, plus keyboard-only checks (K1-K21). See README.md.
// Exit code 1 when a scan has a violation or a check fails, 0 otherwise. Results and screenshots of failed steps go
// into out/ (git-ignored).
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const OUT = path.join(HERE, 'out');

// Every setting can come from the environment; the defaults are the local stack of tools/start-video.
const env = (name, fallback) => process.env[name] || fallback;
const BASE = env('A11Y_BASE_URL', 'http://localhost:5199');
const ACCOUNT = { email: env('A11Y_EMAIL', 'alex@example.com'), password: env('A11Y_PASSWORD', 'video-password-123') };
const DB = {
  host: env('A11Y_DB_HOST', 'localhost'),
  port: env('A11Y_DB_PORT', '55432'),
  name: env('A11Y_DB_NAME', 'pagila'),
  user: env('A11Y_DB_USER', 'demo_reader'),
  password: env('A11Y_DB_PASSWORD', 'demo-reader'),
};
const CONNECTION_NAME = 'Accessibility scan';
// The first table of the sample database, copied to a server of another type, and a view converted for it.
const COPY_TABLE = 'public.actor';
const CONVERT_VIEW = 'public.actor_info';
const BROWSER_CHANNEL = env('A11Y_BROWSER_CHANNEL', 'msedge');
// The public start page, which only a server with the demo on shows: scanned when its address is given.
const START_URL = env('A11Y_START_URL', '');
const QUERY = 'select film_id, title, rating, length from film order by title limit 40';

const axeSource = fs.readFileSync(path.join(HERE, 'node_modules', 'axe-core', 'axe.min.js'), 'utf8');

fs.rmSync(OUT, { recursive: true, force: true });
fs.mkdirSync(OUT, { recursive: true });

const scans = [];   // { name, violations: [{ id, impact, help, count, nodes }] }
const checks = [];  // { name, ok, detail }
let failed = false;

const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const shot = (page, name) => page.screenshot({ path: path.join(OUT, `${name}.png`) }).catch(() => {});

// --- axe -----------------------------------------------------------------------------------------------------------

async function scan(page, name) {
  await page.evaluate(axeSource);
  // The editor is left out: it is Monaco's, with an accessibility mode of its own (Alt+F1). Nothing else is.
  const result = await page.evaluate(() => window.axe.run({ exclude: [['.monaco-editor']] }, {
    runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'] },
  }));
  const violations = result.violations.map(v => ({
    id: v.id,
    impact: v.impact,
    help: v.help,
    count: v.nodes.length,
    nodes: v.nodes.slice(0, 6).map(n => ({ target: n.target.join(' '), html: n.html.slice(0, 200), summary: n.failureSummary })),
  }));
  scans.push({ name, violations });
  if (violations.length === 0) {
    console.log(`A  ${name}: ok`);
  } else {
    failed = true;
    console.log(`A  ${name}: ${violations.map(v => `${v.id} x${v.count}`).join(', ')}`);
    await shot(page, name);
  }
}

// --- keyboard checks -----------------------------------------------------------------------------------------------

function record(name, ok, detail = '') {
  checks.push({ name, ok, detail });
  console.log(`K  ${name}: ${ok ? 'ok' : `FAIL ${detail}`}`);
  if (!ok) failed = true;
}

// A check that polls a condition in the page for up to `timeout` ms (the app renders after the key).
async function eventually(page, fn, arg, timeout = 3000) {
  try {
    await page.waitForFunction(fn, arg, { timeout, polling: 50 });
    return true;
  } catch {
    return false;
  }
}

const describeFocus = page => page.evaluate(() => {
  const el = document.activeElement;
  if (!el || el === document.body) return 'nothing (body)';
  const text = (el.getAttribute('aria-label') || el.textContent || '').trim().slice(0, 40);
  return `<${el.tagName.toLowerCase()}${el.getAttribute('role') ? ` role=${el.getAttribute('role')}` : ''}> "${text}"`;
});

// The text of the tree's active node: aria-activedescendant -> that node's aria-labelledby text.
const activeNodeLabel = page => page.evaluate(() => {
  const tree = document.querySelector('[role=tree][aria-label="Connections"]');
  const active = tree && document.getElementById(tree.getAttribute('aria-activedescendant') ?? '');
  const labelId = active?.getAttribute('aria-labelledby');
  return labelId ? document.getElementById(labelId)?.textContent?.trim() ?? null : null;
});

const activeNodeExpanded = page => page.evaluate(() => {
  const tree = document.querySelector('[role=tree][aria-label="Connections"]');
  return document.getElementById(tree?.getAttribute('aria-activedescendant') ?? '')?.getAttribute('aria-expanded') ?? null;
});

// Puts the keyboard's starting point at the very top of the page, as if the page had just loaded.
const toPageTop = page => page.evaluate(() => {
  document.activeElement?.blur();
  document.body.tabIndex = -1;
  document.body.focus();
  document.body.removeAttribute('tabindex');
  window.scrollTo(0, 0);
});

// ArrowDown, or ArrowRight on a collapsed node of the path to the target, until the target is the active node.
// Lazy loading makes a node's children appear a moment after ArrowRight, so each key waits for the tree to settle.
async function walkTreeTo(page, label, pathLabels) {
  for (let i = 0; i < 20; i++) {
    const current = await activeNodeLabel(page);
    if (current === label) return true;
    const key = (await activeNodeExpanded(page)) === 'false' && pathLabels.includes(current) ? 'ArrowRight' : 'ArrowDown';
    await page.keyboard.press(key);
    await sleep(key === 'ArrowRight' ? 1200 : 150);
  }
  return (await activeNodeLabel(page)) === label;
}

// --- a server of another type --------------------------------------------------------------------------------------

// The reviews of Copy Table and Convert to… need a connected server of another type. The scan is about the screen, so it answers for one
// itself instead of starting a second database: these are the API's answers (docs/api.md), with every kind of remark in them.
const OTHER = { id: 'a11y-other-server', name: 'Other type', database: 'shop' };
const REVIEW = {
  columns: [
    { name: 'actor_id', sourceType: 'integer', targetName: 'actor_id', targetType: 'int', canStop: null,
      remarks: [{ weight: 'Loss', text: "The source numbers this column in steps of 10, which isn't copied." }] },
    { name: 'first_name', sourceType: 'text', targetName: 'first_name', targetType: 'nvarchar(max)', canStop: null, remarks: [] },
    { name: 'rating', sourceType: 'numeric', targetName: 'rating', targetType: 'decimal(38,10)', canStop: 'The copy stops if a number is NaN or Infinity.',
      remarks: [{ weight: 'Fact', text: 'The source sets no limit to the digits. SQL Server needs one: 28 before the point and 10 after it.' }] },
    { name: 'last_name', sourceType: 'text', targetName: 'last_name', targetType: 'nvarchar(max)', canStop: null,
      remarks: [{ weight: 'Blocks', text: "The name is longer than SQL Server's 128 characters." }] },
    { name: 'secret', sourceType: 'text', targetName: null, targetType: null, canStop: null,
      remarks: [{ weight: 'Loss', text: "Not copied: you aren't allowed to read it." }] },
  ],
  remarks: [{ weight: 'Fact', text: 'The primary key is nonclustered.' }],
  notInNewTable: "The new table doesn't get the source's defaults, indexes and foreign keys.",
  blocker: "Column last_name: The name is longer than SQL Server's 128 characters.",
  script: 'CREATE TABLE [dbo].[actor_copy] ([actor_id] int);',
};

// The review of several tables: one that can be copied, with every remark that doesn't stop it, and one that can't. The real
// answer has the tables that were asked for, so the two names are the ones the walk ticks.
const COPY_TABLES = ['actor', 'category'];
const BATCH_REVIEW = {
  tables: [
    { table: COPY_TABLES[0], error: null, review: { ...REVIEW, blocker: null, columns: REVIEW.columns.filter(c => c.name !== 'last_name') } },
    { table: COPY_TABLES[1], error: null, review: REVIEW },
  ],
};

// The answers of api/objectConversion for that server: no AI service is asked. A taken name and a long definition, so the
// form shows its choice and its warning, and every kind of check in the review.
const CONVERSION_CHECK = { problem: null, existingKind: 'view', whyNotReplace: null, mayBeCutOff: true };
const CONVERSION = {
  notConverted: null,
  statement: 'CREATE VIEW [dbo].[actor_info] AS SELECT actor_id FROM dbo.actor',
  whyNotCreate: null,
  script: '-- Converted from PostgreSQL 17 by Cloudflare Workers AI. Check it before you run it.\n'
    + 'CREATE OR ALTER VIEW [dbo].[actor_info] AS SELECT actor_id FROM dbo.actor\nGO\n',
  checks: [
    { kind: 'Missing', text: 'The table "film_actor" isn\'t in the target database.' },
    { kind: 'Changed', text: 'The procedure became a function.' },
    { kind: 'Check', text: 'Texts are compared without regard to case in the target.' },
  ],
  provider: 'Cloudflare Workers AI',
  schemaTruncated: true,
};

// The assistant's answer on a query plan, with everything the dialog can show: the SQL, the points, and both of its remarks.
const PLAN_ANSWER = {
  text: 'Most of the work is the Seq Scan on actor.\n- It reads every row for the filter.\n- An index takes space and makes writing slower.',
  sql: 'CREATE INDEX idx_actor_last_update ON public.actor (last_update);',
  provider: 'Cloudflare Workers AI',
  schemaTruncated: true,
  cutOff: true,
};

// A second server, of the sample database's own type, for Copy Tables… into existing tables: its schema has tables of the names
// the walk ticks. Without a review, the foreign key check is asked from the form, where a refusal of it is shown.
const SAME = { id: 'a11y-same-server', name: 'Same type', database: 'shop' };
const EXISTING = {
  connectionId: SAME.id, dataSource: 'same', databaseName: SAME.database, searchPath: ['public'], schemas: ['public'],
  relations: COPY_TABLES.map(name => ({ schema: 'public', name, kind: 'table', columns: [] })),
  functions: [], caseSensitive: true, truncated: false,
};
const REFUSAL = 'public.film_category refers to category and isn\'t picked, so the rows of category can\'t be replaced. '
  + 'Pick it too, or leave category out.';
// The end of a copy that added rows, with a table in each part of the report. The copy's id is the one that was posted.
const BATCH_FINISHED = {
  status: 'Failed', elapsedMs: 1200, error: null, errorCode: null, oldRows: null,
  tables: [
    { table: COPY_TABLES[0], status: 'Completed', rowsCopied: 200, notes: ['The identity column keeps the values of the source.'],
      error: null, errorCode: null },
    { table: COPY_TABLES[1], status: 'Failed', rowsCopied: 0, notes: [], errorCode: null,
      error: 'duplicate key value violates unique constraint "category_pkey"' },
  ],
};

// --- no copy is ever started ---------------------------------------------------------------------------------------

// A Replace deletes rows, so no request that starts a copy of several tables may reach a server. The guard is on the whole
// context and never passes one on: it answers the one that the report's step expects, which adds rows, and fails the run for
// any other. A route of the page would take precedence over it, so none is ever made for this address.
const START_OF_BATCH = /\/api\/tableCopy\/batch\/?(\?.*)?$/i;
let answerStart = null;     // set by the step that starts a copy: it gets the request's body

async function guardStarts(context) {
  await context.route(START_OF_BATCH, async route => {
    const body = route.request().postDataJSON();
    const answer = answerStart;
    answerStart = null;
    if (!answer || body?.mode !== 'Append') {
      record('no copy of several tables is started but the expected one', false, `mode ${body?.mode}`);
      await route.abort();
      return;
    }
    await route.fulfill({ status: 202, contentType: 'application/json', body: JSON.stringify({ id: body.copyId }) });
    answer(body);
  });
}

// The hub's messages pass through, and the scan can put one of its own to the page: no copy runs that would send it. It has to
// be in place before the app opens its socket.
let hubSocket = null;

async function listenToHub(page) {
  await page.routeWebSocket(/\/batchCommandResult(\?|$)/, socket => {
    socket.connectToServer();
    hubSocket = socket;
  });
}

// SignalR's JSON protocol: an invocation (type 1), ended by the record separator.
const sendHubMessage = (target, message) => hubSocket.send(`${JSON.stringify({ type: 1, target, arguments: [message] })}\x1e`);

// From the plan to the dialog, by keyboard.
async function openPlanDialog(page) {
  await page.getByRole('button', { name: 'Ask AI about this plan' }).filter({ visible: true }).focus();
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', { name: 'Ask AI about this plan' });
  await dialog.getByRole('region', { name: 'Plan text' }).waitFor({ timeout: 10000 });
  return dialog;
}

async function askAboutPlan(dialog) {
  await dialog.getByRole('button', { name: 'Explain the plan' }).click();
  await dialog.getByRole('button', { name: 'Open in new tab' }).waitFor({ timeout: 10000 });
  await sleep(500);       // Explain the plan fades from the primary to the secondary color
}

const json = body => route => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });

// Fills the connect dialog for a server that the scan answers for.
async function connectFakeServer(page, server, { type, host, user, connected }) {
  await page.route('**/api/databaseConnection/connect', json({
    connectionId: server.id, connectionName: server.name, serverName: host, serverType: type, userName: user,
    databaseName: server.database, savedConnectionId: null, features: ['CopyTable', 'CopyFromOtherTypes', 'Scripts', 'RunQueries'],
    hostNameInCertificate: null, ...connected,
  }));
  await page.getByRole('button', { name: 'New connection', exact: true }).first().click();
  const dialog = page.getByRole('dialog');
  // With saved connections the dialog starts on one of them; its first button is the empty form.
  const empty = dialog.getByRole('button', { name: 'New connection', exact: true });
  await dialog.getByLabel('Host', { exact: true }).waitFor();
  await sleep(500);
  if (await empty.isVisible()) await empty.click();
  await dialog.getByLabel('Server type').selectOption(type);
  await dialog.getByLabel('Name', { exact: true }).fill(server.name);
  await dialog.getByLabel('Host', { exact: true }).fill(host);
  await dialog.getByLabel('User', { exact: true }).fill(user);
  await dialog.getByLabel('Password', { exact: true }).fill('not-used');
  await dialog.getByRole('button', { name: 'Connect', exact: true }).click();
  await dialog.waitFor({ state: 'detached' });
  await page.unroute('**/api/databaseConnection/connect');
}

async function connectSameServer(page) {
  await page.route(`**/api/databaseSchema/databases/${SAME.id}`, json({
    connectionId: SAME.id, dataSource: 'same', databases: [{ internalId: '6', name: SAME.database }],
  }));
  await page.route(`**/api/databaseSchema/completion/${SAME.id}*`, json(EXISTING));
  await connectFakeServer(page, SAME, {
    type: 'PostgreSQL', host: 'same', user: 'postgres', connected: { port: 5432, encryption: 'prefer', trustServerCertificate: false },
  });
}

async function connectOtherServer(page) {
  await page.route(`**/api/databaseSchema/databases/${OTHER.id}`, json({
    connectionId: OTHER.id, dataSource: 'other', databases: [{ internalId: '5', name: OTHER.database }],
  }));
  await page.route(`**/api/databaseSchema/completion/${OTHER.id}*`, json({
    connectionId: OTHER.id, dataSource: 'other', databaseName: OTHER.database, searchPath: ['dbo'], schemas: ['dbo'], relations: [],
    functions: [], caseSensitive: false, truncated: false,
  }));
  await page.route('**/api/tableCopy/review', json(REVIEW));
  await page.route('**/api/tableCopy/batch/review', json(BATCH_REVIEW));
  await page.route('**/api/objectConversion/check', json(CONVERSION_CHECK));
  await page.route('**/api/objectConversion/convert', json(CONVERSION));
  await connectFakeServer(page, OTHER, {
    type: 'MS SQL Server', host: 'other', user: 'sa', connected: { port: 1433, encryption: 'mandatory', trustServerCertificate: true },
  });
}

// From the tree to the review, by keyboard but for the server's list (a native select opens the system's own window).
async function openCopyReview(page) {
  await page.locator('[role=tree][aria-label="Connections"]').focus();
  await page.keyboard.press('Home');
  if (!(await walkTreeTo(page, COPY_TABLE, [CONNECTION_NAME, 'Databases', DB.name, 'Tables']))) throw new Error(`Could not reach ${COPY_TABLE} by keyboard`);
  await page.keyboard.press('Enter');
  await page.getByRole('menuitem', { name: 'Copy Table to Another Server…' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Server', { exact: true }).selectOption(OTHER.id);
  // A database list the app couldn't read would leave the field on "Loading…", a state no real server leaves it in.
  await dialog.getByLabel('Database', { exact: true }).and(dialog.locator('select:not([disabled])')).waitFor({ timeout: 10000 });
  const name = dialog.getByLabel('New table name');
  await name.focus();
  await dialog.locator('[data-actions] button[type=submit]:not([disabled])', { hasText: 'Review' }).waitFor({ timeout: 10000 });
  await page.keyboard.press('Enter');
  await dialog.getByRole('heading', { name: 'Review the copy into a new table' }).waitFor({ timeout: 10000 });
}

// From the database's menu to the form of Copy Tables….
async function openCopyTablesDialog(page) {
  await page.locator('[role=tree][aria-label="Connections"]').focus();
  await page.keyboard.press('Home');
  if (!(await walkTreeTo(page, DB.name, [CONNECTION_NAME, 'Databases']))) throw new Error(`Could not reach ${DB.name} by keyboard`);
  await page.keyboard.press('Enter');
  await page.getByRole('menuitem', { name: 'Copy Tables…' }).click();
  const dialog = page.getByRole('dialog', { name: 'Copy tables' });
  // The other server is picked by itself: it is the first one that isn't the tables' own.
  await dialog.getByLabel('Database', { exact: true }).and(dialog.locator('select:not([disabled])')).waitFor({ timeout: 10000 });
  await dialog.getByLabel('Tables of').selectOption('public');
  return dialog;
}

async function tickTables(page, dialog) {
  for (const table of COPY_TABLES) {
    await dialog.getByRole('checkbox', { name: table, exact: true }).focus();
    await page.keyboard.press('Space');
  }
}

// The form with two tables ticked, which openCopyTablesReview takes on to the review.
async function openCopyTablesForm(page) {
  const dialog = await openCopyTablesDialog(page);
  await tickTables(page, dialog);
  await dialog.locator('[data-actions] button[type=submit]:not([disabled])', { hasText: 'Review 2 tables' }).waitFor({ timeout: 10000 });
  await sleep(500);       // the button fades to its enabled color
  return dialog;
}

// The form for the server of the same type, into existing tables: the mode picked and two tables ticked, by keyboard.
async function openCopyIntoExisting(page, mode, button) {
  const dialog = await openCopyTablesDialog(page);
  await dialog.getByLabel('To server').selectOption(SAME.id);
  await dialog.getByLabel('Database', { exact: true }).and(dialog.locator('select:not([disabled])')).waitFor({ timeout: 10000 });
  await dialog.getByRole('radio', { name: mode }).focus();
  await page.keyboard.press('Space');
  await tickTables(page, dialog);
  await dialog.locator('[data-actions] button[type=submit]:not([disabled])', { hasText: button }).waitFor({ timeout: 10000 });
  await sleep(500);       // the button fades to its enabled color
  return dialog;
}

async function openCopyTablesReview(page, dialog) {
  await dialog.locator('[data-actions] button[type=submit]').focus();
  await page.keyboard.press('Enter');
  await dialog.getByRole('heading', { name: 'Review the copy of 2 tables' }).waitFor({ timeout: 10000 });
}

// From the tree to the form of Convert to…, and on to the review.
async function openConvertForm(page) {
  await page.locator('[role=tree][aria-label="Connections"]').focus();
  // The arrow keys only walk down here, and past an open list of tables too far: it is closed on the way.
  await page.keyboard.press('Home');
  if (!(await walkTreeTo(page, 'Tables', [CONNECTION_NAME, 'Databases', DB.name]))) throw new Error('Could not reach Tables by keyboard');
  if ((await activeNodeExpanded(page)) === 'true') await page.keyboard.press('ArrowLeft');
  if (!(await walkTreeTo(page, CONVERT_VIEW, ['Programmability', 'Views']))) throw new Error(`Could not reach ${CONVERT_VIEW} by keyboard`);
  await page.keyboard.press('Enter');
  await page.getByRole('menuitem', { name: 'Convert to…' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Server', { exact: true }).selectOption(OTHER.id);
  await dialog.getByRole('radio', { name: 'Replace the existing one' }).waitFor({ timeout: 10000 });
  return dialog;
}

async function openConvertReview(page, dialog) {
  await dialog.getByRole('radio', { name: 'Replace the existing one' }).check();
  await dialog.getByLabel('Name', { exact: true }).focus();
  await dialog.locator('[data-actions] button[type=submit]:not([disabled])').waitFor({ timeout: 10000 });
  await page.keyboard.press('Enter');
  await dialog.getByRole('heading', { name: 'Review the new view' }).waitFor({ timeout: 10000 });
}

// --- the walk ------------------------------------------------------------------------------------------------------

const browser = await chromium.launch({ channel: BROWSER_CHANNEL, headless: true });
const context = await browser.newContext({ viewport: { width: 1536, height: 864 } });
const page = await context.newPage();
let step = 'start';

try {
  await guardStarts(context);
  await listenToHub(page);

  // SQLite is offered only by a server that has a folder for its files. The scanned one has none, so the answer says it has.
  // Convert to… and the plan's Ask AI are there only with an AI assistant, which the scanned server doesn't have either.
  await page.route('**/api/auth/settings', async route => {
    const response = await route.fetch();
    await route.fulfill({
      response,
      json: { ...await response.json(), sqliteEnabled: true, assistant: { providers: ['Cloudflare Workers AI'] } },
    });
  });

  // The public start page, in both themes, each in a context of its own: a visitor, without the settings changed above.
  if (START_URL) {
    for (const [colorScheme, name] of [['light', 'start-page'], ['dark', 'start-page-dark']]) {
      step = name;
      const visitor = await browser.newContext({ viewport: { width: 1536, height: 864 }, colorScheme });
      const start = await visitor.newPage();
      await start.goto(START_URL);
      await start.locator('h1').waitFor();
      await scan(start, name);
      await visitor.close();
    }
  }

  // 1. The sign-in pages, signed out.
  step = 'login';
  await page.goto(`${BASE}/login`);
  await page.getByRole('button', { name: 'Sign in', exact: true }).waitFor();
  await scan(page, 'login');

  step = 'register';
  await page.goto(`${BASE}/register`);
  await page.getByRole('heading').first().waitFor();
  await sleep(500);
  await scan(page, 'register');

  // 2. Sign in. The connect dialog opens by itself on an empty workspace.
  step = 'sign-in';
  await page.goto(`${BASE}/login`);
  await page.getByLabel('Email').fill(ACCOUNT.email);
  await page.getByLabel('Password', { exact: true }).fill(ACCOUNT.password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  const host = page.getByLabel('Host', { exact: true });
  await host.waitFor({ timeout: 30000 });
  await sleep(500);

  step = 'connect-dialog';
  await scan(page, 'connect-dialog');
  record('K1 the focus is inside the dialog', await eventually(page, () => !!document.activeElement?.closest('[role=dialog]')),
    await describeFocus(page));

  step = 'K2';
  let leftAt = null;
  for (let i = 1; i <= 30 && leftAt === null; i++) {
    await page.keyboard.press('Tab');
    const inside = await page.evaluate(() => !!document.activeElement?.closest('[role=dialog], [data-above-dialogs]'));
    if (!inside) leftAt = `Tab ${i}: focus on ${await describeFocus(page)}`;
  }
  record('K2 30 Tabs never leave the dialog or the top bar', leftAt === null, leftAt ?? '');

  // SQLite has no fields. Back to PostgreSQL for the connection below.
  step = 'connect-dialog-sqlite';
  await page.getByLabel('Server type').selectOption('SQLite');
  await page.getByText('Nothing to fill in').waitFor();
  await scan(page, 'connect-dialog-sqlite');
  await page.getByLabel('Server type').selectOption('PostgreSQL');
  await host.waitFor();

  // 3. Connect. A saved connection of an earlier run (the local stack keeps its account) is reused by overwriting.
  step = 'connect';
  await page.getByLabel('Name').fill(CONNECTION_NAME);
  await host.fill(DB.host);
  await page.getByLabel('Port', { exact: true }).fill(DB.port);
  await page.getByLabel('Database').fill(DB.name);
  await page.getByLabel('User', { exact: true }).fill(DB.user);
  await page.getByLabel('Password', { exact: true }).fill(DB.password);
  await page.getByRole('button', { name: 'Connect', exact: true }).click();
  await page.getByRole('treeitem', { name: 'Databases', exact: true }).waitFor({ timeout: 30000 });
  await sleep(1000);

  // 4. The skip link, the tree, its menu.
  step = 'K3';
  await toPageTop(page);
  await page.keyboard.press('Tab');
  record('K3 the first Tab focuses the skip link', await page.evaluate(() =>
    document.activeElement?.tagName === 'A' && document.activeElement.textContent?.trim() === 'Skip to the query area'),
    await describeFocus(page));

  step = 'K4';
  await toPageTop(page);
  let reachedTree = false;
  for (let i = 1; i <= 15 && !reachedTree; i++) {
    await page.keyboard.press('Tab');
    reachedTree = await page.evaluate(() => document.activeElement?.getAttribute('role') === 'tree');
  }
  record('K4 the tree is reached within 15 Tabs', reachedTree, await describeFocus(page));
  if (!reachedTree) throw new Error('The tree never got the focus');

  step = 'K5';
  const atDatabase = await walkTreeTo(page, DB.name, [CONNECTION_NAME, 'Databases']);
  record(`K5 the arrow keys reach the node ${DB.name}`, atDatabase, `active node: ${await activeNodeLabel(page)}`);
  if (!atDatabase) throw new Error('Could not reach the database node by keyboard');
  await page.keyboard.press('Enter');
  record('K5 Enter opens the node menu on its first item',
    await eventually(page, () => document.activeElement?.getAttribute('role') === 'menuitem'), await describeFocus(page));
  await page.keyboard.press('Escape');
  record('K5 Escape closes the menu and the focus is back on the tree',
    await eventually(page, () => document.activeElement?.getAttribute('role') === 'tree'), await describeFocus(page));
  await scan(page, 'workspace');

  // 5. A query with a result.
  step = 'query';
  await page.keyboard.press('Enter');
  await page.getByRole('menuitem', { name: 'New Query for this database' }).waitFor();
  record('K5 the first menu item is "New Query for this database"',
    await eventually(page, () => document.activeElement?.textContent?.trim() === 'New Query for this database'),
    await describeFocus(page));
  await page.keyboard.press('Enter');
  const editor = page.locator('.monaco-editor .view-lines').filter({ visible: true }).first();
  await editor.waitFor({ timeout: 15000 });
  await editor.click();
  // A new query tab starts with template text.
  await page.keyboard.press('Control+A');
  await page.keyboard.press('Delete');
  await page.keyboard.type(QUERY);
  await page.keyboard.press('Escape');       // closes the suggestion list, which would take Ctrl+Enter's Enter
  await page.keyboard.press('Control+Enter');
  await page.locator('[role=grid]').filter({ visible: true }).first().waitFor({ timeout: 30000 });
  await sleep(500);
  await scan(page, 'result-grid');

  // The grid extras, on that result. A range of cells in the column `length`: its sum and average are in the status bar,
  // and a click on them opens all the totals.
  step = 'totals';
  const grid = page.locator('[role=grid]').filter({ visible: true }).first();
  const cell = (row, column) => grid.locator(`[role=gridcell][data-row="${row}"][data-col="${column}"]`);
  await cell(0, 3).click();
  await cell(4, 3).click({ modifiers: ['Shift'] });
  await page.getByRole('button', { name: '5 rows × 1 column' }).filter({ hasText: 'Sum' }).click();
  const totals = page.getByRole('dialog', { name: 'Totals of the selection' });
  await totals.getByText('Median', { exact: true }).waitFor({ timeout: 10000 });
  await scan(page, 'totals');
  await page.keyboard.press('Escape');
  await totals.waitFor({ state: 'detached' });

  // One row as a record: first in the dialog, which a new browser opens, then beside the grid.
  step = 'record-dialog';
  await cell(0, 1).click();                 // the grid has the focus again
  await page.keyboard.press('Shift+Enter');
  const recordDialog = page.getByRole('dialog', { name: 'Row 1 of 40' });
  await recordDialog.getByRole('table', { name: 'Row 1', exact: true }).waitFor({ timeout: 10000 });
  await scan(page, 'record-dialog');
  step = 'record-panel';
  await recordDialog.getByRole('button', { name: 'Show beside the grid' }).click();
  const recordPanel = page.getByRole('region', { name: 'Record', exact: true });
  await recordPanel.getByRole('table', { name: 'Row 1', exact: true }).waitFor({ timeout: 10000 });
  await scan(page, 'record-panel');
  await recordPanel.getByRole('button', { name: 'Close the record panel' }).click();
  await recordPanel.waitFor({ state: 'detached' });

  // Rows colored by their rating, with the legend, and selected cells among them. The colors stay on: the dark theme's
  // scan of them is at the end of the walk.
  step = 'row-colors';
  await cell(0, 2).click({ button: 'right' });
  await page.getByRole('menuitem', { name: 'Color rows by rating' }).click();
  const colorLegend = page.getByRole('group', { name: 'Row colors by rating' }).filter({ visible: true });
  await colorLegend.waitFor({ timeout: 10000 });
  await cell(2, 3).click({ modifiers: ['Shift'] });
  await sleep(500);
  await scan(page, 'row-colors');

  // 6. A dialog: the history.
  step = 'history';
  const historyButton = page.getByRole('button', { name: 'History', exact: true });
  await historyButton.click();
  await page.getByRole('dialog').first().waitFor();
  record('K6 the focus is inside the History dialog', await eventually(page, () => !!document.activeElement?.closest('[role=dialog]')),
    await describeFocus(page));
  await scan(page, 'history-dialog');
  await page.keyboard.press('Escape');
  record('K7 Escape closes the dialog and the focus is back on History',
    await eventually(page, () => !document.querySelector('[role=dialog]') && document.activeElement?.textContent?.trim() === 'History'),
    await describeFocus(page));

  // 7. The query plan.
  step = 'plan';
  await page.getByRole('button', { name: 'Explain', exact: true }).filter({ visible: true }).click();
  await page.locator('[role=tree][aria-label="Query plan"]').filter({ visible: true }).waitFor({ timeout: 30000 });
  await sleep(500);
  await scan(page, 'plan');

  // The AI assistant for the plan, before and after its answer. The script answers itself: no AI service is asked.
  step = 'plan-assistant';
  await page.route('**/api/assistant/*', route => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(PLAN_ANSWER) }));
  let planDialog = await openPlanDialog(page);
  record('K16 the focus is on the plan text, which the keyboard can scroll',
    await eventually(page, () => document.activeElement?.getAttribute('aria-label') === 'Plan text'), await describeFocus(page));
  await scan(page, 'plan-assistant');
  await askAboutPlan(planDialog);
  await scan(page, 'plan-assistant-answer');
  await page.keyboard.press('Escape');
  record('K17 Escape closes the dialog and the focus is back on Ask AI',
    await eventually(page, () => !document.querySelector('[role=dialog]') && document.activeElement?.getAttribute('aria-label') === 'Ask AI about this plan'),
    await describeFocus(page));

  // 8. The diagram, opened from the database's menu by keyboard.
  step = 'diagram';
  await page.locator('[role=tree][aria-label="Connections"]').focus();
  if (!(await walkTreeTo(page, DB.name, [CONNECTION_NAME, 'Databases']))) throw new Error('Could not reach the database node again');
  await page.keyboard.press('Enter');
  await page.getByRole('menuitem', { name: 'Show diagram' }).click();
  await sleep(3000);
  await scan(page, 'diagram');

  // The workspace tabs: the menu, pinning and moving, by keyboard. Afterwards the strip is as it was before.
  step = 'tabs';
  const focusActiveTab = () => page.locator('[role=tab][aria-selected=true][id^="tab-"]').first().focus();
  // The place of the focused tab in the strip, -1 when the focus is elsewhere.
  const focusedTabIs = (index, pinned) => eventually(page, ([at, isPinned]) => {
    const tabs = [...document.querySelectorAll('[role=tablist][aria-label="Open tabs"] [role=tab]')];
    return tabs.indexOf(document.activeElement) === at && document.activeElement.textContent.includes('pinned') === isPinned;
  }, [index, pinned]);
  await focusActiveTab();
  await page.keyboard.press('Shift+F10');
  record('K11 Shift+F10 on a tab opens its menu on Pin',
    await eventually(page, () => document.activeElement?.getAttribute('role') === 'menuitem' && document.activeElement.textContent === 'Pin'),
    await describeFocus(page));
  await page.keyboard.press('Enter');
  record('K12 the pinned tab is first and has the focus', await focusedTabIs(0, true), await describeFocus(page));
  await scan(page, 'tabs-pinned');
  await page.keyboard.press('Shift+F10');
  await page.keyboard.press('Enter');        // Unpin: it stays first
  await focusedTabIs(0, false);
  await page.keyboard.press('Control+Shift+ArrowRight');
  record('K13 Ctrl+Shift+Right moves the tab and keeps the focus', await focusedTabIs(1, false), await describeFocus(page));

  // 9. The review of a copy to another database type.
  step = 'copy-review';
  await connectOtherServer(page);
  await openCopyReview(page);
  record('K8 the focus is on the heading of the review',
    await eventually(page, () => document.activeElement?.tagName === 'H2' && !!document.activeElement.closest('[role=dialog]')), await describeFocus(page));
  await page.keyboard.press('Tab');
  record('K10 Tab from the heading goes to the table of columns',
    await eventually(page, () => document.activeElement?.getAttribute('role') === 'region'
      && document.activeElement.getAttribute('aria-label') === 'Columns of the copy'), await describeFocus(page));
  await scan(page, 'copy-review');
  await page.keyboard.press('Escape');
  record('K9 Escape closes the review and the focus is on the tree again',
    await eventually(page, () => !document.querySelector('[role=dialog]') && document.activeElement?.getAttribute('role') === 'tree'), await describeFocus(page));

  // 10. Copy Tables…, of the database: the form, then the review of all tables.
  step = 'copy-tables';
  let dialog = await openCopyTablesForm(page);
  await scan(page, 'copy-tables');
  step = 'copy-tables-review';
  await openCopyTablesReview(page, dialog);
  record('K18 the focus is on the heading of the review of several tables',
    await eventually(page, () => document.activeElement?.tagName === 'H2' && !!document.activeElement.closest('[role=dialog]')), await describeFocus(page));
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter');        // the first table's details, the one that can't be copied
  await dialog.getByRole('region', { name: `Columns of ${COPY_TABLES[1]}` }).waitFor({ timeout: 10000 });
  await scan(page, 'copy-tables-review');
  await page.keyboard.press('Escape');
  record('K19 Escape closes Copy Tables and the focus is on the tree again',
    await eventually(page, () => !document.querySelector('[role=dialog]') && document.activeElement?.getAttribute('role') === 'tree'), await describeFocus(page));

  // Into existing tables, replacing the rows: the form, a refusal of the foreign key check, and the question, which is never
  // answered: the dialog is closed from it.
  step = 'copy-tables-replace';
  await connectSameServer(page);
  let refusal = REFUSAL;
  await page.route('**/api/tableCopy/batch/check', route => json({ refusal })(route));
  dialog = await openCopyIntoExisting(page, 'Existing tables: replace the rows', 'Replace rows of 2 tables…');
  await scan(page, 'copy-tables-replace');
  step = 'copy-tables-refused';
  await dialog.locator('[data-actions] button[type=submit]').focus();
  await page.keyboard.press('Enter');
  await dialog.getByRole('alert').filter({ hasText: REFUSAL }).waitFor({ timeout: 10000 });
  await sleep(500);
  await scan(page, 'copy-tables-refused');
  step = 'copy-tables-confirm';
  refusal = null;
  await dialog.locator('[data-actions] button[type=submit]:not([disabled])').focus();
  await page.keyboard.press('Enter');
  await dialog.getByRole('heading', { name: 'Delete all rows of 2 tables?' }).waitFor({ timeout: 10000 });
  record('K20 the focus is on the heading of the question before rows are deleted',
    await eventually(page, () => document.activeElement?.tagName === 'H2'
      && document.activeElement.textContent === 'Delete all rows of 2 tables?'), await describeFocus(page));
  await sleep(500);
  await scan(page, 'copy-tables-confirm');
  await page.keyboard.press('Escape');
  record('K21 Escape closes the question and the focus is on the tree again',
    await eventually(page, () => !document.querySelector('[role=dialog]') && document.activeElement?.getAttribute('role') === 'tree'), await describeFocus(page));

  // The report, with both of its parts. It is of a copy that adds rows: the answer to the start and the outcome are the scan's.
  step = 'copy-tables-report';
  dialog = await openCopyIntoExisting(page, 'Existing tables: add the rows', 'Copy 2 tables');
  const started = new Promise(resolve => { answerStart = resolve; });
  await dialog.locator('[data-actions] button[type=submit]').focus();
  await page.keyboard.press('Enter');
  const posted = await Promise.race([started, sleep(10000).then(() => null)]);
  if (!posted) throw new Error('The copy was never posted');
  sendHubMessage('TableCopyBatchFinished', { copyId: posted.copyId, ...BATCH_FINISHED });
  await dialog.getByRole('region', { name: 'Report' }).waitFor({ timeout: 10000 });
  await dialog.getByRole('heading', { name: 'Not done (1)', exact: true }).waitFor();
  await dialog.getByRole('heading', { name: 'Done (1)', exact: true }).waitFor();
  await sleep(500);
  await scan(page, 'copy-tables-report');
  await page.keyboard.press('Escape');

  // 11. Convert to…, of a view: the form, then the review.
  step = 'convert-form';
  dialog = await openConvertForm(page);
  await scan(page, 'convert-form');
  step = 'convert-review';
  await openConvertReview(page, dialog);
  record('K14 the focus is on the heading of the conversion\'s review',
    await eventually(page, () => document.activeElement?.tagName === 'H2' && !!document.activeElement.closest('[role=dialog]')), await describeFocus(page));
  await scan(page, 'convert-review');
  await page.keyboard.press('Escape');
  record('K15 Escape closes the conversion and the focus is on the tree again',
    await eventually(page, () => !document.querySelector('[role=dialog]') && document.activeElement?.getAttribute('role') === 'tree'), await describeFocus(page));

  // 12. The dark theme.
  step = 'dark';
  await page.getByRole('button', { name: 'Switch to dark theme' }).click();
  await sleep(600);
  await scan(page, 'diagram-dark');
  await page.getByRole('tab').first().click();
  await sleep(600);
  await scan(page, 'workspace-dark');
  step = 'plan-assistant-dark';
  planDialog = await openPlanDialog(page);
  await askAboutPlan(planDialog);
  await scan(page, 'plan-assistant-dark');
  await page.keyboard.press('Escape');
  step = 'copy-review-dark';
  await openCopyReview(page);
  await scan(page, 'copy-review-dark');
  await page.keyboard.press('Escape');
  step = 'copy-tables-dark';
  dialog = await openCopyTablesForm(page);
  await scan(page, 'copy-tables-dark');
  await openCopyTablesReview(page, dialog);
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter');
  await dialog.getByRole('region', { name: `Columns of ${COPY_TABLES[1]}` }).waitFor({ timeout: 10000 });
  await scan(page, 'copy-tables-review-dark');
  await page.keyboard.press('Escape');
  step = 'convert-review-dark';
  dialog = await openConvertForm(page);
  await scan(page, 'convert-form-dark');
  await openConvertReview(page, dialog);
  await scan(page, 'convert-review-dark');
  await page.keyboard.press('Escape');
  await page.getByRole('dialog').waitFor({ state: 'detached' });

  // The plan took the place of the result, so the query runs again. The query tab has kept the colors.
  step = 'row-colors-dark';
  await editor.click();
  await page.keyboard.press('Control+Enter');
  await colorLegend.waitFor({ timeout: 30000 });
  await sleep(500);
  await scan(page, 'row-colors-dark');
} catch (error) {
  // A step that can't go on (an element never showed up) fails the run; the screenshot shows where it stood.
  failed = true;
  record(`step "${step}" completed`, false, String(error?.message ?? error).split('\n')[0]);
  await shot(page, `step-${step}`);
}

fs.writeFileSync(path.join(OUT, 'results.json'), JSON.stringify({ scans, checks }, null, 2));
await browser.close();

const scansWithViolations = scans.filter(s => s.violations.length > 0).length;
const failedChecks = checks.filter(c => !c.ok).length;
console.log(`\n${scans.length} scans (${scansWithViolations} with violations), ${checks.length} checks (${failedChecks} failed). Results: ${path.join(OUT, 'results.json')}`);
process.exit(failed ? 1 : 0);

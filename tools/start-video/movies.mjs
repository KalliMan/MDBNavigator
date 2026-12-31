// Films the four short movies at the top of the start page, each about the length of a breath:
//   node movies.mjs ai        a question to the AI assistant, its query, the result
//   node movies.mjs slow      a slow query, the step at fault in its plan, the query rewritten
//   node movies.mjs copy      four tables from PostgreSQL to SQL Server, from the database's menu
//   node movies.mjs convert   a stored procedure from SQL Server to PostgreSQL: the old code, the review, the new code
// Frames and cues go into work/frames-<name>/; cut.mjs makes the MP4 and says what the cues do. SEED and --dry as for
// record.mjs.
import {
  BASE, TAKE, between, browser, click, clickWhenEnabled, collapse, connectSaved, cue, dialogButton, expand,
  failIfQueryFailed, glide, host, mark, moveTo, newQuery, page, pick, pos, sleep, startRecording, stopRecording,
  treeMenu, treeNode, typeText, view, visibleButton, wiggle,
} from './film.mjs';
import { MOVIE_CONNECTIONS } from './common.mjs';

const PG = MOVIE_CONNECTIONS.postgres.name, MSSQL = MOVIE_CONNECTIONS.mssql.name;
// The subquery runs once for each of the million rows. The rewrite asks for all sensors at once: the same 50 rows.
const SLOW_QUERY = `-- The latest reading of every sensor
select sensor, taken_at, value
from demo.measurements m
where taken_at = (
    select max(taken_at) from demo.measurements where sensor = m.sensor
)`;

const scenes = { ai, slow, copy, convert };
if (!scenes[TAKE]) throw new Error('Usage: node movies.mjs ai|slow|copy|convert [--dry]');

// Off camera: connect to what the movie needs, so it starts in the middle of the work.
await page.goto(BASE);
await visibleButton('Connect').waitFor();
await page.locator('button[aria-pressed][aria-pressed="true"]', { hasText: PG }).waitFor();
await visibleButton('Connect').click();
await host.waitFor({ state: 'hidden', timeout: 30000 });
await treeNode(PG, 'Databases', 'pagila');
await scenes[TAKE]();
await stopRecording();
await browser.close();

async function ai() {
  await newQuery(PG, 'pagila');
  await page.keyboard.press('Delete');
  await glide(690, 420, 3);
  await sleep(700);
  await startRecording();
  await sleep(350);
  await click(visibleButton('Ask AI'));
  await page.getByLabel('Describe the query').waitFor();
  await sleep(between(450, 650));
  await typeText('Top 5 customers by totla');       // a slip, noticed and fixed
  await sleep(between(260, 420));
  await page.keyboard.press('Backspace'); await sleep(between(110, 170));
  await page.keyboard.press('Backspace'); await sleep(between(150, 230));
  await typeText('al payments');
  await sleep(between(350, 550));
  await mark('question');
  await click(visibleButton('Write SQL'));
  cue('wait');
  await glide(pos.x - between(180, 240), pos.y - between(150, 200), 0.5);
  const insert = visibleButton('Insert into editor');
  await insert.waitFor({ timeout: 60000 });
  cue('waited');
  await sleep(300);
  await wiggle();
  await sleep(1100);                                 // time to read it
  await mark('answer');
  await click(insert);
  await sleep(between(500, 750));
  await click(visibleButton('Run'));
  await sleep(900);
  await failIfQueryFailed('The assistant\'s query');
  await glide(between(560, 640), between(500, 540), 0.8);
  await sleep(1700);
  await mark('result');
}

async function slow() {
  // The time above the plan. The second pattern matches only a time under a second.
  const anyTime = /Execution [\d,.]+ ms/, shortTime = /Execution \d{1,3}(\.\d+)? ms/;
  const summary = pattern => page.getByText(pattern).filter({ visible: true }).first();

  // Off camera: the movie opens on the finished query.
  await newQuery(PG, 'pagila');
  await page.keyboard.insertText(SLOW_QUERY);
  await page.keyboard.press('Shift+Tab');            // the editor indents the last bracket
  await page.keyboard.press('Escape');
  await glide(700, 330, 3);
  await sleep(1200);
  await startRecording();
  await sleep(350);
  await wiggle();
  await sleep(1500);                                 // time to read it
  await mark('query');
  await click(visibleButton('Analyze'));
  cue('wait');
  await glide(pos.x - between(60, 100), pos.y + between(200, 240), 0.6);
  await summary(anyTime).waitFor({ timeout: 60000 });
  cue('waited');
  await sleep(900);
  // The pointer rests between two columns, so it covers no number.
  const step = page.getByRole('tree', { name: 'Query plan' }).getByRole('treeitem', { name: /Index Only Scan/ });
  await click(step, { fx: 0.56, spread: 0.02 });
  await sleep(700);
  cue('poster');
  await sleep(1700);                                 // time to read it
  await mark('plan');
  const where = page.locator('.monaco-editor .view-line').filter({ hasText: 'where', visible: true }).first();
  await click(where, { fx: 0.3, spread: 0.1 });
  await sleep(between(150, 250));
  await page.keyboard.press('Home');
  await page.keyboard.press('Control+Shift+End');
  await sleep(between(350, 500));
  // The editor adds the last bracket itself, on a line of its own.
  await typeText('where (sensor, taken_at) in (\nselect sensor, max(taken_at) from demo.measurements group by sensor');
  await page.keyboard.press('Escape');
  await sleep(between(350, 500));
  await mark('rewritten');
  await click(visibleButton('Analyze'));
  await summary(shortTime).waitFor({ timeout: 30000 });
  await failIfQueryFailed('The rewritten query');
  await moveTo(summary(anyTime), { fx: 0.9, fy: 0.8, spread: 0.04 });   // beside the time, not on it
  await sleep(2200);
  await mark('result');
}

async function copy() {
  await connectSaved(MSSQL);
  await treeNode(MSSQL, 'Databases', 'pagila_copy');
  await collapse(MSSQL, 'Databases', 'sakila');
  await collapse(PG, 'Databases', 'pagila');
  await glide(620, 380, 3);
  await sleep(1200);
  await startRecording();
  await sleep(350);
  // The movie opens on the menu, and the menu stays long enough to be read: it is where the visitor will start too.
  const row = await treeNode(PG, 'Databases', 'pagila');
  await moveTo(row.locator('span[id$="-label"]'), { fx: 0.4 });
  cue('start');
  await sleep(400);
  await click(row.locator('span[id$="-label"]'), { fx: 0.4 });
  await sleep(1000);
  const entry = page.getByRole('menuitem', { name: 'Copy Tables…', exact: true });
  await moveTo(entry, { fx: 0.3 });
  await sleep(500);
  cue('poster');
  await sleep(600);
  await click(entry, { fx: 0.3 });
  const database = page.getByLabel('Database', { exact: true });
  const list = page.getByRole('region', { name: 'List of tables' });
  await database.waitFor();
  await list.waitFor();
  await sleep(between(350, 500));
  await pick(database, 'pagila_copy');
  await sleep(between(350, 500));
  await mark('form');
  for (const name of ['actor', 'category', 'city', 'customer']) {
    const box = list.locator('label', { hasText: new RegExp(`^${name}$`) });
    if (!(await inView(box, list))) { await page.mouse.wheel(0, 110); await sleep(between(300, 420)); }
    await click(box, { fx: 0.3, spread: 0.3 });
    await sleep(between(90, 260));
  }
  await sleep(between(350, 500));
  await mark('ticked');
  const review = visibleButton('Review 4 tables');
  for (let i = 0; i < 12; i++) {                     // the button lies below the picture until the dialog is scrolled
    const b = await review.boundingBox();
    if (b && b.y + b.height < view.height - 12) break;
    await page.mouse.wheel(0, 120);
    await sleep(between(110, 190));
  }
  await sleep(between(250, 400));
  await clickWhenEnabled(review);
  const start = visibleButton('Copy 4 tables');
  await start.waitFor({ timeout: 12000 });
  await sleep(between(400, 550));
  await click(page.locator('summary', { hasText: 'customer' }).first(), { fx: 0.12 });
  await sleep(1300);                                 // the columns' new types
  await wiggle();
  await mark('review');
  await click(start);
  await dialogButton('Close').waitFor({ timeout: 12000 });
  await glide(pos.x - between(300, 360), pos.y - between(200, 240), 0.8);
  await sleep(1700);
  await mark('copied');
}

async function convert() {
  await connectSaved(MSSQL);
  await collapse(PG, 'Databases', 'pagila');
  await collapse(MSSQL, 'Databases', 'pagila_copy');
  const path = [MSSQL, 'Databases', 'sakila', 'Programmability', 'Stored Procedures'];
  await expand(...path.slice(0, 3));
  await expand(...path.slice(0, 4));
  await expand(...path);
  await expand(PG, 'Databases', 'pagila');
  await expand(PG, 'Databases', 'pagila', 'Programmability');
  const functions = await treeNode(PG, 'Databases', 'pagila', 'Programmability', 'Functions');
  const procedure = await treeNode(...path, 'dbo.top_customers');
  // The movie opens on the procedure as it is, in the editor.
  await treeMenu(procedure, 'Query Definition');
  await page.locator('.monaco-editor .view-line', { hasText: 'nocount' }).first().waitFor();
  await tallEditor();
  await glide(860, 480, 3);
  await sleep(1200);
  await startRecording();
  await sleep(350);
  await wiggle();
  await sleep(1500);                                 // time to read it
  await mark('source');
  await treeMenu(procedure, 'Convert to…');
  const start = visibleButton('Convert');
  await start.waitFor();
  await sleep(between(700, 900));
  await mark('form');
  await clickWhenEnabled(start);
  cue('wait');
  await glide(pos.x - between(180, 240), pos.y - between(120, 160), 0.6);
  const create = visibleButton('Create');
  await create.waitFor({ timeout: 240000 });
  cue('waited');
  await sleep(700);                                  // what to check
  // The script begins with the same remarks as comments: down to the code, which is what the visitor came for.
  const script = page.getByRole('region', { name: 'New script' });
  await script.locator('span[class^="mtk"]').first().waitFor();   // in the editor's colours
  await moveTo(script, { fx: 0.6, fy: 0.5, spread: 0.1, speed: 0.8 });
  for (let i = 0; i < 12 && !(await showsCode(script)); i++) {
    await page.mouse.wheel(0, 60);
    await sleep(between(90, 150));
  }
  await sleep(700);
  cue('poster');
  await sleep(1500);                                 // time to read it
  await mark('review');
  await click(create);
  await dialogButton('Close').waitFor({ timeout: 12000 });
  await sleep(700);
  await mark('created');
  await click(dialogButton('Close'));
  await sleep(between(250, 400));
  // Then what came out of it, in the editor too: the new function, opened from the tree of the other server.
  await click(functions.locator('button[aria-label="Expand"]'), { spread: 0.1 });
  const created = page.getByRole('treeitem', { name: /^public\.top_customers/ }).first();
  await created.waitFor({ timeout: 12000 });
  await sleep(between(300, 450));
  await treeMenu(created, 'Query Definition');
  await page.locator('.monaco-editor .view-line', { hasText: 'top_customers' }).filter({ visible: true }).first().waitFor();
  await sleep(between(250, 400));
  await tallEditor();
  await sleep(2400);                                 // time to read it
  await mark('result');
}

// Pulls the divider under the editor down, so a whole definition is in view.
async function tallEditor() {
  const b = await page.locator('.monaco-editor').filter({ visible: true }).first().boundingBox();
  await glide(b.x + b.width * 0.55, b.y + b.height + 2, 1);
  await sleep(between(80, 160));
  await page.mouse.down();
  await glide(pos.x + between(-10, 10), view.height - 130, 0.9);
  await sleep(between(60, 120));
  await page.mouse.up();
}

// The CREATE line is the first one in view, or the script can't go further down.
async function showsCode(script) {
  return script.evaluate(pre => {
    const line = pre.textContent.split('\n').findIndex(text => /^\s*create\b/i.test(text));
    const top = line * parseFloat(getComputedStyle(pre).lineHeight);
    return pre.scrollTop >= top - 10 || pre.scrollTop + pre.clientHeight >= pre.scrollHeight - 1;
  });
}

async function inView(locator, list) {
  const b = await locator.boundingBox(), l = await list.boundingBox();
  return b && b.y >= l.y && b.y + b.height <= Math.min(l.y + l.height, view.height - 8);
}

// Films the three short movies at the top of the start page, each about the length of a breath:
//   node movies.mjs ai        a question to the AI assistant, its query, the result
//   node movies.mjs copy      four tables from PostgreSQL to SQL Server, from the database's menu
//   node movies.mjs convert   a stored procedure from SQL Server to PostgreSQL
// Frames and cues go into work/frames-<name>/; cut.mjs makes the MP4 and says what the cues do. SEED and --dry as for
// record.mjs.
import {
  BASE, TAKE, between, browser, click, clickWhenEnabled, collapse, connectSaved, cue, dialogButton, expand,
  failIfQueryFailed, glide, host, mark, moveTo, newQuery, page, pick, pos, sleep, startRecording, stopRecording,
  treeMenu, treeNode, typeText, view, visibleButton, wiggle,
} from './film.mjs';
import { MOVIE_CONNECTIONS } from './common.mjs';

const PG = MOVIE_CONNECTIONS.postgres.name, MSSQL = MOVIE_CONNECTIONS.mssql.name;
const scenes = { ai, copy, convert };
if (!scenes[TAKE]) throw new Error('Usage: node movies.mjs ai|copy|convert [--dry]');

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
  const procedure = await treeNode(...path, 'dbo.top_customers');
  await glide(560, 420, 3);
  await sleep(900);
  await startRecording();
  await sleep(350);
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
  await sleep(300);
  await moveTo(page.getByRole('region', { name: 'New script' }), { fx: 0.35, fy: 0.4, spread: 0.1, speed: 0.8 });
  await sleep(800);
  cue('poster');
  await sleep(800);                                  // time to read it
  await mark('review');
  await click(create);
  await dialogButton('Close').waitFor({ timeout: 12000 });
  await glide(pos.x - between(260, 320), pos.y - between(180, 220), 0.8);
  await sleep(1700);
  await mark('created');
}

async function inView(locator, list) {
  const b = await locator.boundingBox(), l = await list.boundingBox();
  return b && b.y >= l.y && b.y + b.height <= Math.min(l.y + l.height, view.height - 8);
}

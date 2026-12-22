// Records the start page video: a scripted but human-paced walk through MDBNavigator.
// Frames come from the DevTools screencast of a headless Edge (nothing shows on screen); encode.mjs makes the MP4.
//   node record.mjs          records into work/frames/
//   node record.mjs --dry    the same walk with a screenshot per scene in work/shots/, no frames
// SEED=n picks another take: the pointer's paths and the typing rhythm change, the scenes don't.
import { chromium } from 'playwright-core';
import fs from 'node:fs';
import path from 'node:path';
import { BASE, BROWSER, CONNECTIONS, DEVICE_SCALE, HERE, VIEW, run, workPath } from './common.mjs';

const DRY = process.argv.includes('--dry');
const FRAMES = workPath('frames');
const SHOTS = workPath('shots');

// ---------- randomness that is the same each run, so a good take can be repeated ----------
let seed = Number(process.env.SEED ?? 7);
function rand() { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; }
const between = (a, b) => a + (b - a) * rand();

// ---------- browser ----------
if (!fs.existsSync(workPath('state.json'))) throw new Error('Run node setup.mjs first.');
// Every take starts from the same data: what the last one imported, edited and copied is put back.
run(process.execPath, [path.join(HERE, 'db.mjs'), 'reset']);
const browser = await chromium.launch(BROWSER);
const context = await browser.newContext({ viewport: VIEW, deviceScaleFactor: DEVICE_SCALE, storageState: workPath('state.json') });

// A drawn pointer: headless Chromium paints none, and a video without one shows clicks happening by themselves.
await context.addInitScript(() => {
  const install = () => {
    if (document.getElementById('__rec_cursor')) return;
    const c = document.createElement('div');
    c.id = '__rec_cursor';
    c.innerHTML = `<svg width="22" height="28" viewBox="0 0 22 28" xmlns="http://www.w3.org/2000/svg">
      <path d="M2 2 L2 22 L7.2 17.4 L10.6 25.2 L14 23.8 L10.7 16.2 L17.6 16.2 Z" fill="#111" stroke="#fff" stroke-width="1.6" stroke-linejoin="round"/></svg>`;
    Object.assign(c.style, {
      position: 'fixed', left: '0', top: '0', zIndex: '2147483647', pointerEvents: 'none',
      transform: 'translate(-100px,-100px)', transformOrigin: '2px 2px', filter: 'drop-shadow(0 1px 1.5px rgba(0,0,0,.35))',
    });
    document.documentElement.appendChild(c);
    let x = -100, y = -100, s = 1;
    const paint = () => { c.style.transform = `translate(${x - 2}px,${y - 2}px) scale(${s})`; };
    window.addEventListener('pointermove', e => { x = e.clientX; y = e.clientY; paint(); }, true);
    window.addEventListener('pointerdown', () => { s = 0.86; paint(); }, true);
    window.addEventListener('pointerup', () => { s = 1; paint(); }, true);

    // Connecting with a saved connection saves it again and says so ('Saved "name".'). The notice means nothing to a
    // viewer and would sit over three scenes, so it is not shown. Other notices ("Saved 1 change.") are.
    new MutationObserver(() => {
      for (const toast of document.querySelectorAll('.Toastify__toast')) {
        if (/^Saved "/.test(toast.textContent ?? '')) toast.style.display = 'none';
      }
    }).observe(document.documentElement, { childList: true, subtree: true });
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', install); else install();
});

const page = await context.newPage();
const sleep = ms => page.waitForTimeout(ms);

// ---------- human-like pointer ----------
let pos = { x: VIEW.width * 0.62, y: VIEW.height * 0.55 };
const easeInOut = t => (t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2);

async function glide(x, y, speed = 1) {
  const dx = x - pos.x, dy = y - pos.y, dist = Math.hypot(dx, dy);
  if (dist < 1) return;
  const duration = Math.min(880, 140 + dist * 0.46 + between(-30, 90)) / speed;
  const steps = Math.max(6, Math.round(duration / 16));
  // A slight arc, as a wrist makes, never a ruler-straight line.
  const bend = between(-0.16, 0.16) * dist;
  const cx = pos.x + dx / 2 - (dy / dist) * bend, cy = pos.y + dy / 2 + (dx / dist) * bend;
  const from = { ...pos };
  for (let i = 1; i <= steps; i++) {
    const t = easeInOut(i / steps), u = 1 - t;
    const px = u * u * from.x + 2 * u * t * cx + t * t * x;
    const py = u * u * from.y + 2 * u * t * cy + t * t * y;
    await page.mouse.move(px, py);
    await sleep(duration / steps);
  }
  pos = { x, y };
}

// Moves to a point inside the element, not its exact centre; long moves sometimes overshoot and come back.
async function moveTo(locator, { fx = 0.5, fy = 0.5, spread = 0.25, speed = 1 } = {}) {
  await locator.waitFor({ state: 'visible', timeout: 15000 });
  const b = await locator.boundingBox();
  const x = b.x + b.width * Math.min(0.92, Math.max(0.08, fx + between(-spread, spread) * 0.5));
  const y = b.y + b.height * Math.min(0.85, Math.max(0.15, fy + between(-spread, spread) * 0.5));
  const dist = Math.hypot(x - pos.x, y - pos.y);
  if (dist > 380 && rand() < 0.45) {
    const k = between(8, 16) / dist;
    await glide(x + (x - pos.x) * k, y + (y - pos.y) * k, speed);
    await sleep(between(40, 110));
    await glide(x, y, 1.6);
  } else {
    await glide(x, y, speed);
  }
}

async function click(locator, opts = {}) {
  await moveTo(locator, opts);
  await sleep(between(60, 150));
  await page.mouse.down();
  await sleep(between(60, 120));
  await page.mouse.up();
}

async function doubleClick(locator, opts = {}) {
  await moveTo(locator, opts);
  await sleep(between(70, 160));
  await page.mouse.down();
  await sleep(between(40, 70));
  await page.mouse.up();
  await sleep(between(60, 100));
  await page.mouse.down({ clickCount: 2 });
  await sleep(between(40, 70));
  await page.mouse.up({ clickCount: 2 });
}

// Picks an option of a native <select>. Its list is a window of the operating system, which a headless browser
// doesn't draw and the screencast wouldn't hold: the pointer goes there and presses, and the value changes.
async function pick(select, value) {
  await moveTo(select, { fx: 0.5, spread: 0.2 });
  await sleep(between(70, 200));
  await page.evaluate(() => window.dispatchEvent(new PointerEvent('pointerdown')));
  await sleep(between(60, 120));
  await page.evaluate(() => window.dispatchEvent(new PointerEvent('pointerup')));
  await sleep(between(350, 550));
  await select.selectOption(value);
}

async function wiggle() {   // the small drift of a hand resting on the mouse
  await glide(pos.x + between(-14, 14), pos.y + between(-8, 8), 2);
}

// ---------- human-like typing (the Escape before Enter is for Monaco) ----------
async function typeText(text) {
  for (const ch of text) {
    if (ch === '\n') {
      await page.keyboard.press('Escape');   // closes an open suggestion list, which would take the Enter
      await sleep(between(60, 140));
      await page.keyboard.press('Enter');
      await sleep(between(160, 320));
      continue;
    }
    await page.keyboard.type(ch);
    let d = between(28, 78);
    if (ch === ' ') d += between(10, 60);
    if (rand() < 0.025) d += between(120, 280);   // a short think
    await sleep(d);
  }
}

// Types a prefix, waits for the suggestion, looks at it for a moment and takes it (arrowing down if needed).
async function typeAndPick(prefix, label) {
  await typeText(prefix);
  const widget = page.locator('.suggest-widget.visible');
  await widget.waitFor({ timeout: 5000 });
  await sleep(between(220, 380));
  const rows = widget.locator('.monaco-list-row');
  const labels = await rows.evaluateAll(els => els.map(e => e.querySelector('.label-name')?.textContent?.trim() ?? ''));
  const index = labels.findIndex(l => l === label);
  if (index < 0) throw new Error(`No suggestion "${label}" after "${prefix}": ${labels.join(', ')}`);
  for (let i = 0; i < index; i++) { await page.keyboard.press('ArrowDown'); await sleep(between(120, 220)); }
  await sleep(between(90, 180));
  await page.keyboard.press('Tab');
  await sleep(between(80, 160));
}

// ---------- frames ----------
const shots = [];
const t0 = Date.now();
async function mark(name) {
  console.log(((Date.now() - t0) / 1000).toFixed(1).padStart(6), name);
  if (DRY) {
    fs.mkdirSync(SHOTS, { recursive: true });
    await page.screenshot({ path: `${SHOTS}/${String(shots.length).padStart(2, '0')}-${name}.png` });
    shots.push(name);
  }
}

let cdp, frameIndex = 0, frameLog = [];
async function startRecording() {
  if (DRY) return;
  fs.rmSync(FRAMES, { recursive: true, force: true });
  fs.mkdirSync(FRAMES);
  cdp = await context.newCDPSession(page);
  cdp.on('Page.screencastFrame', async ({ data, metadata, sessionId }) => {
    const file = `f${String(frameIndex++).padStart(6, '0')}.jpg`;
    fs.writeFileSync(`${FRAMES}/${file}`, Buffer.from(data, 'base64'));
    frameLog.push({ file, t: metadata.timestamp });
    try { await cdp.send('Page.screencastFrameAck', { sessionId }); } catch { /* page closing */ }
  });
  await cdp.send('Page.startScreencast', { format: 'jpeg', quality: 92, maxWidth: VIEW.width, maxHeight: VIEW.height, everyNthFrame: 1 });
}
async function stopRecording() {
  if (DRY) return;
  await cdp.send('Page.stopScreencast');
  await sleep(300);
  fs.writeFileSync(`${FRAMES}/log.json`, JSON.stringify(frameLog));
  console.log(`${frameLog.length} frames, ${(frameLog.at(-1).t - frameLog[0].t).toFixed(1)} s`);
}

// ---------- tree helpers ----------
const PG = CONNECTIONS.postgres.name, MSSQL = CONNECTIONS.mssql.name, MARIADB = CONNECTIONS.mariadb.name;

// The row at the end of a path of labels, e.g. treeNode(MSSQL, 'Databases', 'sakila'). Each step is looked for
// among the children of the one before: three servers have a "Databases" row each, and two a database "sakila".
async function treeNode(...labels) {
  let scope = page.getByRole('navigation', { name: 'Connections' }), row;
  for (const label of labels) {
    row = scope.getByRole('treeitem', { name: label, exact: true }).first();
    await row.waitFor({ timeout: 30000 });
    const children = await row.getAttribute('aria-owns');
    if (children) scope = page.locator(`[id="${children}"]`);
  }
  return row;
}
// The chevron is hidden from assistive technology, so it is found by its attribute, not its role.
async function expand(...labels) {
  const row = await treeNode(...labels);
  if (await row.getAttribute('aria-expanded') !== 'true') {
    await click(row.locator('button[aria-label="Expand"]'), { spread: 0.1 });
    await sleep(between(250, 450));
  }
  return row;
}
async function collapse(...labels) {
  const row = await treeNode(...labels);
  if (await row.getAttribute('aria-expanded') === 'true') {
    await click(row.locator('button[aria-label="Collapse"]'), { spread: 0.1 });
    await sleep(between(250, 450));
  }
}
// A click on a row's text opens its menu.
async function treeMenu(row, item) {
  await click(row.locator('span[id$="-label"]'), { fx: 0.4 });
  await sleep(between(300, 450));
  await click(page.getByRole('menuitem', { name: item, exact: true }), { fx: 0.3 });
}

// ---------- other helpers ----------
const visibleButton = (name, exact = true) => page.getByRole('button', { name, exact }).filter({ visible: true });
const dialogButton = name => page.locator('[data-actions]').getByRole('button', { name, exact: true });
const host = page.getByLabel('Host', { exact: true });

// The + above the tree, the saved connection in the dialog's list, Connect. The passwords are remembered.
async function connectSaved(name) {
  await click(page.getByRole('navigation', { name: 'Connections' }).getByRole('button', { name: 'New connection' }), { spread: 0.1 });
  await host.waitFor();
  await sleep(between(300, 450));
  await click(page.locator('button[aria-pressed]', { hasText: name }), { fx: 0.4 });
  await sleep(between(400, 550));
  await click(visibleButton('Connect'));
  await host.waitFor({ state: 'hidden', timeout: 30000 });
}

async function newQuery(server, database) {
  await treeMenu(await treeNode(server, 'Databases', database), 'New Query for this database');
  await sleep(between(450, 650));
  // A new query tab starts with template text: Ctrl+A, so what comes next replaces it.
  await click(page.locator('.monaco-editor .view-lines').filter({ visible: true }).first(), { fx: 0.3, fy: 0.2 });
  await sleep(250);
  await page.keyboard.press('Control+A');
  await sleep(between(200, 300));
}

// A dialog's main button is disabled while the dialog loads what it needs.
async function clickWhenEnabled(button) {
  await moveTo(button);
  for (let i = 0; i < 100 && !(await button.isEnabled()); i++) await sleep(100);
  await click(button);
}

async function failIfQueryFailed(what) {
  if (await page.getByText('The query failed').filter({ visible: true }).count()) throw new Error(`${what}: the query failed. Record again.`);
}

// ======================================================================================================
// Before the take: the page opens on the connect dialog, whose list shows the three saved connections, with
// PostgreSQL (the one setup.mjs used last) picked.
await page.goto(BASE);
const connect = visibleButton('Connect');
await connect.waitFor();
await page.locator('button[aria-pressed][aria-pressed="true"]', { hasText: PG }).waitFor();
await page.mouse.move(pos.x, pos.y);
await sleep(800);

await startRecording();
await sleep(1000);    // a moment on the dialog: three kinds of server in its list

// 1. PostgreSQL: connect, and look around the tree.
await click(connect);
await host.waitFor({ state: 'hidden', timeout: 30000 });
await mark('connected');
// The eye (and the hand) go over to the tree.
await glide(between(150, 190), between(100, 115), 0.6);
await expand(PG, 'Databases', 'pagila', 'Tables');
await sleep(400);
const filmPath = [PG, 'Databases', 'pagila', 'Tables', 'public.film'];
await expand(...filmPath);
await sleep(400);    // the table's folders load
await moveTo(await treeNode(...filmPath, 'Columns'), { fx: 0.55, speed: 0.8 });
await sleep(450);
await wiggle();
await mark('tree');

// 2. A new query, typed with autocomplete doing part of the work.
await newQuery(PG, 'pagila');
await typeText('select f.title, count(*) as copies\nfrom film f\njoin ');
await typeAndPick('inv', 'inventory');
await typeText(' i on i.');
await typeAndPick('fi', 'film_id');
await typeText(' = f.');
await typeAndPick('fi', 'film_id');
await typeText('\ngrp');                        // a typo, noticed and fixed
await sleep(between(350, 550));
await page.keyboard.press('Backspace'); await sleep(between(110, 180));
await page.keyboard.press('Backspace'); await sleep(between(140, 220));
await typeText('roup by f.title');
await page.keyboard.press('Escape');
await sleep(500);
await mark('typed');

// 3. Run it and sort the result.
await click(visibleButton('Run'));
await sleep(1000);
await failIfQueryFailed('PostgreSQL');
await mark('result');
const copiesHeader = page.locator('[aria-sort]', { hasText: 'copies' }).filter({ visible: true }).first();
await moveTo(copiesHeader, { fx: 0.5, speed: 0.9 });
await sleep(350);
const sortButton = visibleButton('Sort by copies');
await click(sortButton, { spread: 0.05 });
await sleep(between(450, 600));
await click(sortButton, { spread: 0.05 });     // second click: descending
await sleep(1000);
await mark('sorted');

// 4. Explain Analyze: hover Explain for a moment first, then take Analyze.
await moveTo(visibleButton('Explain'));
await sleep(between(400, 600));
await click(visibleButton('Analyze'));
await sleep(1500);
await wiggle();
await sleep(700);
await mark('plan');

// 5. A million rows: they stream in, and the run is stopped partway. In the same tab: the new text replaces the old.
await click(page.locator('.monaco-editor .view-lines').filter({ visible: true }).first(), { fx: 0.3, fy: 0.5 });
await sleep(250);
await page.keyboard.press('Control+A');
await sleep(between(200, 300));
await typeText('select * from demo.');
await typeAndPick('mea', 'measurements');
await page.keyboard.press('Escape');
await sleep(400);
await click(visibleButton('Run'));
await moveTo(page.getByRole('button', { name: 'Stop' }).filter({ visible: true }), { speed: 0.7 });
// A million rows arrive in little more than two seconds here: Stop has to come before that.
await sleep(Number(process.env.STREAM_MS ?? 600));
await mark('streaming');
await click(page.getByRole('button', { name: 'Stop' }).filter({ visible: true }), { spread: 0.05 });
await sleep(1200);
if (!(await page.getByText(/^Query cancelled after/).filter({ visible: true }).count())) {
  throw new Error('Stop came after the last row. Record again with a smaller STREAM_MS.');
}
await mark('stopped');

// 6. SQL Server: connect, and let the assistant write the query, in T-SQL.
await collapse(PG);    // room in the tree for the next server
await connectSaved(MSSQL);
await mark('sqlserver');
await newQuery(MSSQL, 'sakila');
await click(visibleButton('Ask AI'));
const question = page.getByLabel('Describe the query');
await question.waitFor();
await sleep(between(350, 500));
await typeText('Top 10 customers by total payments');
await sleep(between(300, 500));
await click(visibleButton('Write SQL'));
// The answer comes from a real AI service, in a few seconds: the pointer waits where it will appear.
await glide(pos.x - between(260, 330), pos.y - between(300, 350), 0.5);
const insert = visibleButton('Insert into editor');
await insert.waitFor({ timeout: 60000 });
await sleep(1400);    // time to read it
await mark('answer');
await click(insert);
await sleep(between(450, 600));
await click(visibleButton('Run'));
await sleep(1300);
await failIfQueryFailed('The assistant\'s query');
await glide(between(900, 1000), between(480, 520), 0.7);
await sleep(700);
await mark('answer-ran');

// 7. Import a CSV file into a new SQL Server table, and look at its rows.
const mssqlTables = await expand(MSSQL, 'Databases', 'sakila', 'Tables');
await sleep(600);
await treeMenu(mssqlTables, 'Import CSV…');
const file = page.getByLabel('CSV file');
await file.waitFor();
await sleep(between(400, 600));
// The file dialog belongs to the operating system: the click opens it, and the file is handed over here.
const chooser = page.waitForEvent('filechooser');
await click(file, { fx: 0.07, spread: 0.05 });
await (await chooser).setFiles(path.join(HERE, 'new_films.csv'));
await page.getByLabel('Table name').waitFor();
// Over the suggested column types, then down to Import.
await moveTo(page.getByLabel('Type of rental_rate'), { speed: 0.8 });
await sleep(1300);
await wiggle();
await sleep(400);
await mark('import-preview');
await click(dialogButton('Import'));
await dialogButton('Close').waitFor({ timeout: 60000 });
await sleep(1100);
await mark('imported');
await click(dialogButton('Close'));
// The tree loads the tables again, with the new one.
const imported = await treeNode(MSSQL, 'Databases', 'sakila', 'Tables', 'dbo.new_films');
await treeMenu(imported, 'Select TOP 100 Records');
await sleep(1300);
await failIfQueryFailed('The imported table');
await glide(between(880, 980), between(520, 580), 0.7);
await sleep(800);
await mark('import-rows');

// 8. MariaDB: connect, and open the ER diagram: zoom in a little, pick film to light up its relations.
await collapse(MSSQL);
await connectSaved(MARIADB);
await mark('mariadb');
await treeMenu(await treeNode(MARIADB, 'Databases', 'sakila'), 'Show diagram');
// Table keys are JSON: ["schema","name"] (erModel.ts, tableKey). MySQL and MariaDB have no schemas: the database's
// name stands there.
const erHeader = name => page.locator(`[data-er-table='${JSON.stringify(['sakila', name])}'] [data-er-header]`);
const film = erHeader('film');
await film.waitFor({ timeout: 30000 });
await sleep(800);
await mark('diagram');
await moveTo(film, { speed: 0.8 });
for (let i = 0; i < 5; i++) { await page.mouse.wheel(0, -120); await sleep(between(140, 220)); }
await sleep(500);
await click(film, { spread: 0.1 });
await sleep(1500);
await mark('related');

// 9. Edit a table's rows: a cell changed, the statement reviewed, then applied.
await expand(MARIADB, 'Databases', 'sakila', 'Tables');
await sleep(500);
await treeMenu(await treeNode(MARIADB, 'Databases', 'sakila', 'Tables', 'customer'), 'Edit Data');
const grid = page.getByRole('grid', { name: 'Rows of customer' });
await grid.waitFor({ timeout: 30000 });
await sleep(700);
// Columns by their header, counted without the row-number column in front.
const headers = await grid.getByRole('columnheader').allTextContents();
const column = name => headers.findIndex(h => h.startsWith(name)) - 1;
const cell = (row, name) => grid.locator(`[role="gridcell"][data-row="${row}"][data-col="${column(name)}"]`);
await doubleClick(cell(0, 'email'), { fx: 0.3 });
await sleep(between(350, 500));
await page.keyboard.press('Control+A');
await sleep(between(200, 320));
await typeText('mary.smith@example.com');
await sleep(between(250, 400));
await page.keyboard.press('Enter');
await sleep(600);
await mark('edited');
await click(visibleButton('Review changes'));
const apply = visibleButton('Apply');
await apply.waitFor();
await glide(between(640, 720), between(430, 470), 0.7);    // over the statement, reading
await sleep(1700);
await mark('review');
await click(apply);
await sleep(1300);
await mark('applied');

// 10. Copy a table into another database of the server.
await treeMenu(await treeNode(MARIADB, 'Databases', 'sakila', 'Tables', 'rental'), 'Copy Table…');
const database = page.getByLabel('Database', { exact: true });
await database.waitFor();
await sleep(between(400, 550));
await pick(database, 'demo');
await sleep(between(400, 550));
await mark('copy-form');
await clickWhenEnabled(dialogButton('Copy'));
await dialogButton('Close').waitFor({ timeout: 120000 });
await sleep(1500);
await mark('copied');
await click(dialogButton('Close'));
await sleep(500);

// 11. Dark theme, and hold: the three servers in the tree, their tabs above.
await click(page.getByRole('button', { name: 'Switch to dark theme' }));
await sleep(600);
await glide(pos.x - 260, pos.y + 220, 0.6);
await sleep(2000);
await mark('dark');

await stopRecording();
await browser.close();

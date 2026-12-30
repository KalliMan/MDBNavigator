// Records the start page video: a scripted but human-paced walk through MDBNavigator.
// Frames come from the DevTools screencast of a headless Edge (nothing shows on screen); encode.mjs makes the MP4.
//   node record.mjs          records into work/frames/
//   node record.mjs --dry    the same walk with a screenshot per scene in work/shots/, no frames
// SEED=n picks another take: the pointer's paths and the typing rhythm change, the scenes don't.
import path from 'node:path';
import {
  BASE,
  between, browser, click, clickWhenEnabled, collapse, connectSaved, dialogButton, doubleClick, expand,
  failIfQueryFailed, glide, host, mark, moveTo, newQuery, page, pick, pos, sleep, startRecording, stopRecording,
  treeMenu, treeNode, typeAndPick, typeText, visibleButton, wiggle,
} from './film.mjs';
import { CONNECTIONS, HERE } from './common.mjs';

const PG = CONNECTIONS.postgres.name, MSSQL = CONNECTIONS.mssql.name, MARIADB = CONNECTIONS.mariadb.name;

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

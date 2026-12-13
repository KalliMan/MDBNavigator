// Records the start page video: a scripted but human-paced walk through MDBNavigator.
// Frames come from the DevTools screencast of a headless Edge (nothing shows on screen); encode.mjs makes the MP4.
//   node record.mjs          records into work/frames/
//   node record.mjs --dry    the same walk with a screenshot per scene in work/shots/, no frames
// SEED=n picks another take: the pointer's paths and the typing rhythm change, the scenes don't.
import { chromium } from 'playwright-core';
import fs from 'node:fs';
import { BASE, BROWSER, DEVICE_SCALE, VIEW, workPath } from './common.mjs';

const DRY = process.argv.includes('--dry');
const FRAMES = workPath('frames');
const SHOTS = workPath('shots');

// ---------- randomness that is the same each run, so a good take can be repeated ----------
let seed = Number(process.env.SEED ?? 7);
function rand() { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; }
const between = (a, b) => a + (b - a) * rand();

// ---------- browser ----------
if (!fs.existsSync(workPath('state.json'))) throw new Error('Run node setup.mjs first.');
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
  const duration = Math.min(1150, 170 + dist * 0.6 + between(-40, 120)) / speed;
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
  await sleep(between(70, 200));
  await page.mouse.down();
  await sleep(between(60, 120));
  await page.mouse.up();
}

async function wiggle() {   // the small drift of a hand resting on the mouse
  await glide(pos.x + between(-14, 14), pos.y + between(-8, 8), 2);
}

// ---------- human-like typing in Monaco ----------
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
    let d = between(32, 95);
    if (ch === ' ') d += between(10, 60);
    if (rand() < 0.03) d += between(150, 350);   // a short think
    await sleep(d);
  }
}

// Types a prefix, waits for the suggestion, looks at it for a moment and takes it (arrowing down if needed).
async function typeAndPick(prefix, label) {
  await typeText(prefix);
  const widget = page.locator('.suggest-widget.visible');
  await widget.waitFor({ timeout: 5000 });
  await sleep(between(260, 460));
  const rows = widget.locator('.monaco-list-row');
  const labels = await rows.evaluateAll(els => els.map(e => e.querySelector('.label-name')?.textContent?.trim() ?? ''));
  const index = labels.findIndex(l => l === label);
  if (index < 0) throw new Error(`No suggestion "${label}" after "${prefix}": ${labels.join(', ')}`);
  for (let i = 0; i < index; i++) { await page.keyboard.press('ArrowDown'); await sleep(between(140, 260)); }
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
const treeRow = text => page.locator('li > div.h-6', { hasText: new RegExp(`^${text}$`) }).filter({ visible: true }).first();
async function ensureExpanded(text) {
  const row = treeRow(text);
  await row.waitFor({ timeout: 20000 });
  await row.getByRole('button', { name: /^(Expand|Collapse)$/ }).waitFor({ timeout: 20000 });
  if (await row.getByRole('button', { name: 'Collapse' }).count()) return;
  await click(row.getByRole('button', { name: 'Expand' }), { spread: 0.1 });
  await sleep(between(250, 450));
}
async function databaseMenu(item) {
  await click(treeRow('pagila').locator('span.ml-1'), { fx: 0.4 });
  await sleep(between(350, 600));
  await click(page.getByText(item, { exact: true }).filter({ visible: true }), { fx: 0.3 });
}

// ======================================================================================================
// Before the take: the page opens on the connect dialog with the saved connection picked. Unticking "Save
// changes" keeps the take free of a "Saved" notice that means nothing to a viewer.
await page.goto(BASE);
const connect = page.getByRole('button', { name: 'Connect', exact: true });
await connect.waitFor();
const saveBox = page.getByRole('checkbox', { name: /Save changes/ });
if (await saveBox.isChecked()) await saveBox.click();
await page.mouse.move(pos.x, pos.y);
await sleep(800);

await startRecording();
await sleep(700);

// 1. Connect, and look around the tree.
await click(connect);
await mark('connected');
// The tree takes a few seconds to load (about 7 s here, the app's own requests): the eye (and the hand) drift over to it meanwhile.
await glide(between(150, 190), between(100, 115), 0.35);
await ensureExpanded('Sample database \\(Pagila\\)');
await ensureExpanded('Databases');
await ensureExpanded('pagila');
await ensureExpanded('Tables');
await sleep(500);
await ensureExpanded('public\\.film');
await sleep(500);    // the table's folders load
const filmItem = page.locator('li', { has: page.locator(':scope > div.h-6', { hasText: /^public\.film$/ }) });
await moveTo(filmItem.locator('li > div.h-6', { hasText: /^Columns$/ }).first(), { fx: 0.25, speed: 0.8 });
await sleep(600);
await wiggle();
await mark('tree');

// 2. A new query, typed with autocomplete doing part of the work.
await databaseMenu('New Query for this database');
await sleep(between(700, 1000));
await click(page.locator('.monaco-editor .view-lines').first(), { fx: 0.3, fy: 0.2 });
await sleep(400);
await page.keyboard.press('Control+A');
await sleep(between(250, 400));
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
await sleep(700);
await mark('typed');

// 3. Run it and sort the result.
await click(page.getByRole('button', { name: 'Run', exact: true }).filter({ visible: true }));
await sleep(1200);
await mark('result');
const copiesHeader = page.locator('[aria-sort]', { hasText: 'copies' }).filter({ visible: true }).first();
await moveTo(copiesHeader, { fx: 0.5, speed: 0.9 });
await sleep(450);
const sortButton = page.getByRole('button', { name: 'Sort by copies' }).filter({ visible: true });
await click(sortButton, { spread: 0.05 });
await sleep(between(700, 1000));
await click(sortButton, { spread: 0.05 });     // second click: descending
await sleep(1500);
await mark('sorted');

// 4. Explain Analyze: hover Explain for a moment first, then take Analyze.
await moveTo(page.getByRole('button', { name: 'Explain', exact: true }).filter({ visible: true }));
await sleep(between(500, 800));
await click(page.getByRole('button', { name: 'Analyze', exact: true }).filter({ visible: true }));
await sleep(1900);
await wiggle();
await sleep(1100);
await mark('plan');

// 5. A million rows: they stream in, and the run is stopped partway.
await databaseMenu('New Query for this database');
await sleep(between(600, 900));
await click(page.locator('.monaco-editor .view-lines').filter({ visible: true }).first(), { fx: 0.3, fy: 0.2 });
await page.keyboard.press('Control+A');
await sleep(between(250, 400));
await typeText('select * from demo.');
await typeAndPick('mea', 'measurements');
await page.keyboard.press('Escape');
await sleep(500);
await click(page.getByRole('button', { name: 'Run', exact: true }).filter({ visible: true }));
await moveTo(page.getByRole('button', { name: 'Stop' }).filter({ visible: true }), { speed: 0.7 });
await sleep(Number(process.env.STREAM_MS ?? 2000));
await mark('streaming');
await click(page.getByRole('button', { name: 'Stop' }).filter({ visible: true }), { spread: 0.05 });
await sleep(1800);
await mark('stopped');

// 6. The ER diagram: open, zoom in a little, pick film, drag a table.
await databaseMenu('Show diagram');
await sleep(1500);
await mark('diagram');
// Table keys are JSON: ["schema","name"] (erModel.ts, tableKey).
const erHeader = name => page.locator(`[data-er-table='${JSON.stringify(['public', name])}'] [data-er-header]`);
const film = erHeader('film');
await moveTo(film, { speed: 0.8 });
for (let i = 0; i < 5; i++) { await page.mouse.wheel(0, -120); await sleep(between(160, 260)); }
await sleep(700);
await click(film, { spread: 0.1 });
await sleep(1700);
await mark('related');
const other = erHeader('language');
if (await other.isVisible().catch(() => false)) {
  await moveTo(other, { spread: 0.1 });
  await sleep(250);
  await page.mouse.down();
  await sleep(120);
  await glide(pos.x - between(70, 100), pos.y - between(50, 80), 0.6);   // away from film, not onto it
  await sleep(100);
  await page.mouse.up();
  await sleep(900);
}

// 7. Dark theme, and hold.
await click(page.getByRole('button', { name: 'Switch to dark theme' }));
await sleep(600);
await glide(pos.x - 260, pos.y + 220, 0.6);
await sleep(2000);
await mark('dark');

await stopRecording();
await browser.close();

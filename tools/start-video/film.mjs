// What both films need: the tour (record.mjs) and the four short movies (movies.mjs). The browser with a drawn
// pointer, the human-like mouse and keyboard, the frames, and the app's tree and dialogs.
// The take is named by the first argument (ai, slow, copy, convert); without one it is the tour.
//   --dry    a screenshot per mark in work/shots*/, no frames
// SEED=n picks another take: the pointer's paths and the typing rhythm change, the scenes don't.
import { chromium } from 'playwright-core';
import fs from 'node:fs';
import path from 'node:path';
import { BASE, BROWSER, DEVICE_SCALE, HERE, MOVIE_VIEW, VIEW, run, workPath } from './common.mjs';

export { BASE };

const DRY = process.argv.includes('--dry');
export const TAKE = process.argv.slice(2).find(a => !a.startsWith('--')) ?? 'tour';   // tour, ai, slow, copy, convert
const tour = TAKE === 'tour';
export const view = tour ? VIEW : MOVIE_VIEW;
const FRAMES = workPath(tour ? 'frames' : `frames-${TAKE}`);
const SHOTS = workPath(tour ? 'shots' : `shots-${TAKE}`);
const STATE = workPath(tour ? 'state.json' : 'state-movies.json');

// ---------- randomness that is the same each run, so a good take can be repeated ----------
let seed = Number(process.env.SEED ?? 7);
function rand() { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; }
export const between = (a, b) => a + (b - a) * rand();

// ---------- browser ----------
if (!fs.existsSync(STATE)) throw new Error(`Run node setup.mjs${tour ? '' : ' movies'} first.`);
// Every take starts from the same data: what the last one imported, edited and copied is put back.
run(process.execPath, [path.join(HERE, 'db.mjs'), tour ? 'reset' : 'movies']);
export const browser = await chromium.launch(BROWSER);
const context = await browser.newContext({ viewport: view, deviceScaleFactor: DEVICE_SCALE, storageState: STATE });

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

export const page = await context.newPage();
export const sleep = ms => page.waitForTimeout(ms);

// ---------- human-like pointer ----------
export let pos = { x: view.width * 0.62, y: view.height * 0.55 };
const easeInOut = t => (t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2);

export async function glide(x, y, speed = 1) {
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
export async function moveTo(locator, { fx = 0.5, fy = 0.5, spread = 0.25, speed = 1 } = {}) {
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

export async function click(locator, opts = {}) {
  await moveTo(locator, opts);
  await sleep(between(60, 150));
  await page.mouse.down();
  await sleep(between(60, 120));
  await page.mouse.up();
}

export async function doubleClick(locator, opts = {}) {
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
export async function pick(select, value) {
  await moveTo(select, { fx: 0.5, spread: 0.2 });
  await sleep(between(70, 200));
  await page.evaluate(() => window.dispatchEvent(new PointerEvent('pointerdown')));
  await sleep(between(60, 120));
  await page.evaluate(() => window.dispatchEvent(new PointerEvent('pointerup')));
  await sleep(between(350, 550));
  await select.selectOption(value);
}

export async function wiggle() {   // the small drift of a hand resting on the mouse
  await glide(pos.x + between(-14, 14), pos.y + between(-8, 8), 2);
}

// ---------- human-like typing (the Escape before Enter is for Monaco) ----------
export async function typeText(text) {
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
export async function typeAndPick(prefix, label) {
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
const cues = [];
// A moment that cut.mjs needs, on the clock of the frames.
export function cue(name) { cues.push({ cue: name, t: Date.now() / 1000 }); }

const shots = [];
const t0 = Date.now();
export async function mark(name) {
  console.log(((Date.now() - t0) / 1000).toFixed(1).padStart(6), name);
  if (DRY) {
    fs.mkdirSync(SHOTS, { recursive: true });
    await page.screenshot({ path: `${SHOTS}/${String(shots.length).padStart(2, '0')}-${name}.png` });
    shots.push(name);
  }
}

let cdp, frameIndex = 0, frameLog = [];
export async function startRecording() {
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
  await cdp.send('Page.startScreencast', { format: 'jpeg', quality: 92, maxWidth: view.width, maxHeight: view.height, everyNthFrame: 1 });
}
export async function stopRecording() {
  if (DRY) return;
  await cdp.send('Page.stopScreencast');
  await sleep(300);
  fs.writeFileSync(`${FRAMES}/log.json`, JSON.stringify(frameLog));
  fs.writeFileSync(`${FRAMES}/cues.json`, JSON.stringify(cues));
  console.log(`${frameLog.length} frames, ${(frameLog.at(-1).t - frameLog[0].t).toFixed(1)} s`);
}

// ---------- tree helpers ----------
// The row at the end of a path of labels, e.g. treeNode(MSSQL, 'Databases', 'sakila'). Each step is looked for
// among the children of the one before: three servers have a "Databases" row each, and two a database "sakila".
export async function treeNode(...labels) {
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
export async function expand(...labels) {
  const row = await treeNode(...labels);
  if (await row.getAttribute('aria-expanded') !== 'true') {
    await click(row.locator('button[aria-label="Expand"]'), { spread: 0.1 });
    await sleep(between(250, 450));
  }
  return row;
}
export async function collapse(...labels) {
  const row = await treeNode(...labels);
  if (await row.getAttribute('aria-expanded') === 'true') {
    await click(row.locator('button[aria-label="Collapse"]'), { spread: 0.1 });
    await sleep(between(250, 450));
  }
}
// A click on a row's text opens its menu.
export async function treeMenu(row, item) {
  await click(row.locator('span[id$="-label"]'), { fx: 0.4 });
  await sleep(between(300, 450));
  await click(page.getByRole('menuitem', { name: item, exact: true }), { fx: 0.3 });
}

// ---------- other helpers ----------
export const visibleButton = (name, exact = true) => page.getByRole('button', { name, exact }).filter({ visible: true });
export const dialogButton = name => page.locator('[data-actions]').getByRole('button', { name, exact: true });
export const host = page.getByLabel('Host', { exact: true });

// The + above the tree, the saved connection in the dialog's list, Connect. The passwords are remembered.
export async function connectSaved(name) {
  await click(page.getByRole('navigation', { name: 'Connections' }).getByRole('button', { name: 'New connection' }), { spread: 0.1 });
  await host.waitFor();
  await sleep(between(300, 450));
  await click(page.locator('button[aria-pressed]', { hasText: name }), { fx: 0.4 });
  await sleep(between(400, 550));
  await click(visibleButton('Connect'));
  await host.waitFor({ state: 'hidden', timeout: 30000 });
}

export async function newQuery(server, database) {
  await treeMenu(await treeNode(server, 'Databases', database), 'New Query for this database');
  await sleep(between(450, 650));
  // A new query tab starts with template text: Ctrl+A, so what comes next replaces it.
  await click(page.locator('.monaco-editor .view-lines').filter({ visible: true }).first(), { fx: 0.3, fy: 0.2 });
  await sleep(250);
  await page.keyboard.press('Control+A');
  await sleep(between(200, 300));
}

// A dialog's main button is disabled while the dialog loads what it needs.
export async function clickWhenEnabled(button) {
  await moveTo(button);
  for (let i = 0; i < 100 && !(await button.isEnabled()); i++) await sleep(100);
  await click(button);
}

export async function failIfQueryFailed(what) {
  if (await page.getByText('The query failed').filter({ visible: true }).count()) throw new Error(`${what}: the query failed. Record again.`);
}

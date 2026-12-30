// Checks the built website (website/, "npm run preview" there, so the security policy of its pages applies): no
// accessibility violations, the movie and the tour play, the demo links and the copy button work, nothing is wider than
// the window, the text is there without JavaScript, and the browser reports no errors. One line per check; exit code 1
// when one fails. It never calls the demo's server.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const SITE = process.env.WEBSITE_URL || 'http://localhost:4173/';
const BROWSER_CHANNEL = process.env.A11Y_BROWSER_CHANNEL || 'msedge';
const DEMO_LINK = 'https://demo.mdbnavigator.com/demo';
// The README's lines, which the "Copy the commands" button must give.
const COMMANDS = 'git clone https://github.com/KalliMan/MDBNavigator.git\ncd MDBNavigator\ndocker compose up --build';

const axeSource = fs.readFileSync(path.join(HERE, 'node_modules', 'axe-core', 'axe.min.js'), 'utf8');

const browser = await chromium.launch({ channel: BROWSER_CHANNEL, headless: true });
const problems = [];
let failed = false;

function report(name, ok, detail = '') {
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${detail ? ` (${detail})` : ''}`);
  if (!ok) failed = true;
}

async function open(address = '', options = {}) {
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 }, ...options });
  const page = await context.newPage();
  // A violation of the security policy and a page React can't take over both show here.
  page.on('console', m => { if (m.type() === 'error' || m.type() === 'warning') problems.push(m.text()); });
  page.on('pageerror', e => problems.push(e.message));
  await page.goto(new URL(address, SITE).href);
  await page.locator('h1').waitFor();
  return page;
}

const movieOf = page => page.getByRole('region', { name: 'MDB Navigator at work' }).locator('video');

async function movieState(page) {
  return movieOf(page).evaluate(v => ({ paused: v.paused, time: v.currentTime }));
}

// Waits up to `timeout` ms for the movie to be playing.
async function moviePlays(page, timeout) {
  const deadline = Date.now() + timeout;
  for (;;) {
    const state = await movieState(page);
    if (!state.paused && state.time > 1) return { ok: true, detail: '' };
    if (Date.now() > deadline) return { ok: false, detail: JSON.stringify(state) };
    await new Promise(r => setTimeout(r, 100));
  }
}

// The same rules as scan.mjs.
async function axe(page, name) {
  await page.evaluate(axeSource);
  const violations = await page.evaluate(async () => (await window.axe.run(document, {
    runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'] },
  })).violations.map(v => `${v.id} x${v.nodes.length}: ${v.nodes.slice(0, 3).map(n => n.target.join(' ')).join(', ')}`));
  report(`no accessibility violations: ${name}`, violations.length === 0, violations.join('; '));
}

// 1. axe. The movie is paused first: the screen then holds still.
for (const colorScheme of ['light', 'dark']) {
  const page = await open('', { colorScheme });
  await page.getByRole('button', { name: 'Pause the movie' }).click();
  await axe(page, `front page, ${colorScheme}`);
  await page.context().close();
}
const notFound = await open('404.html');
await axe(notFound, '404 page');
await notFound.context().close();

// 2. The movie.
const page = await open();
const plays = await moviePlays(page, 5000);
report('the movie plays by itself', plays.ok, plays.detail);
const still = await open('', { reducedMotion: 'reduce' });
await still.waitForTimeout(2000);
const waiting = await movieState(still);
report('less motion: the movie waits', waiting.paused, JSON.stringify(waiting));
await still.context().close();

// 3. The tour.
const tour = page.getByLabel('Two-minute tour of MDB Navigator');
await tour.scrollIntoViewIfNeeded();
const played = await tour.evaluate(async v => {
  v.muted = true;
  await v.play();
  await new Promise(r => setTimeout(r, 2500));
  return { time: v.currentTime, error: v.error?.code ?? null };
});
report('the tour plays', played.error === null && played.time > 1, JSON.stringify(played));

// 4. The links into the demo, which are not opened.
const links = await page.locator('a', { hasText: 'Try the demo' }).evaluateAll(all => all.map(a => a.href));
report('every "Try the demo" link is the invite form', links.length > 0 && links.every(l => l === DEMO_LINK), links.join(', '));

// The topic pages are found through the sitemap and the footer. Each address must be in both, and answer.
const listed = [...(await (await fetch(new URL('sitemap.xml', SITE))).text()).matchAll(/<loc>([^<]+)<\/loc>/g)]
  .map(match => new URL(match[1]).pathname).filter(address => address !== '/');
const guides = await page.getByRole('navigation', { name: 'Guides' }).locator('a').evaluateAll(all => all.map(a => a.getAttribute('href')));
const wrong = [...listed.filter(a => !guides.includes(a)), ...guides.filter(a => !listed.includes(a))];
for (const address of guides) {
  const answer = await fetch(new URL(address, SITE), { redirect: 'manual' });
  await answer.text();
  if (answer.status !== 200) wrong.push(`${address} answers ${answer.status}`);
}
report('the guides in the footer are the ones in the sitemap', guides.length > 0 && wrong.length === 0, wrong.join(', '));

// 5. The copy button.
await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: new URL(SITE).origin });
await page.getByRole('button', { name: 'Copy the commands' }).click();
await page.getByRole('button', { name: 'Copied' }).waitFor({ timeout: 2000 }).catch(() => undefined);
const copied = (await page.evaluate(() => navigator.clipboard.readText())).replaceAll('\r\n', '\n');
report('"Copy the commands" copies the three lines', copied === COMMANDS, copied === COMMANDS ? '' : JSON.stringify(copied));

// 6. The widths.
for (const width of [1440, 768, 390, 360]) {
  await page.setViewportSize({ width, height: 900 });
  await page.waitForTimeout(300);
  const scroll = await page.evaluate(() => document.documentElement.scrollWidth);
  // The page's own clip hides what sticks out from scrollWidth, so each part is measured too.
  const outside = await page.evaluate(limit => [...document.querySelectorAll('body *')]
    .filter(e => e.getBoundingClientRect().right > limit + 0.5)
    .map(e => `${e.tagName.toLowerCase()} "${(e.textContent ?? '').trim().slice(0, 30)}"`)
    .slice(0, 5), width);
  report(`nothing is wider than ${width} px`, scroll <= width && outside.length === 0, scroll <= width ? outside.join(', ') : `${scroll} px`);
}
await page.context().close();

// 7. Without JavaScript the text is still there.
const plain = await open('', { javaScriptEnabled: false });
const heading = await plain.locator('h1').isVisible();
const section = await plain.getByRole('heading', { name: 'Change database, keep your tables' }).isVisible();
report('without JavaScript the text is there', heading && section);
await plain.context().close();

// 8.
await browser.close();
report('no browser errors', problems.length === 0, problems.join(' | '));
process.exit(failed ? 1 : 0);

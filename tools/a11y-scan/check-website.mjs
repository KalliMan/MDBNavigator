// Checks the built website (website/, "npm run preview" there, so the security policy of its pages applies): on the front
// page, /features/, /copy-tables/, /copy-tables-step-by-step/, /databases/ and the page of each database no accessibility
// violations, the movie and the tour play, the demo links (none in the header) and the copy button work, nothing is wider than the window (except
// what is in a table that scrolls by itself), the pictures load, the links to a part of a page find it, the pages of the
// sitemap are linked and answer, the text is there without JavaScript, and the browser reports no errors. One line per
// check; exit code 1 when one fails. It never calls the demo's server.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const SITE = process.env.WEBSITE_URL || 'http://localhost:4173/';
const BROWSER_CHANNEL = process.env.A11Y_BROWSER_CHANNEL || 'msedge';
const DEMO_LINK = 'https://demo.mdbnavigator.com/demo';
// The pages besides the front page, which has checks of its own.
const DATABASE_PAGES = ['postgresql', 'sql-server', 'mysql', 'oracle', 'sqlite', 'mongodb'].map(id => `databases/${id}/`);
const SUBPAGES = ['features/', 'copy-tables/', 'copy-tables-step-by-step/', 'databases/', ...DATABASE_PAGES];
// These have pictures; a page that should have some but has none fails.
const PICTURE_PAGES = ['features/', 'copy-tables/', 'copy-tables-step-by-step/', 'databases/oracle/'];
// How many pages are checked at the same time: one after the other, the many pages take too long.
const PAGES_AT_ONCE = 4;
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

// Runs `check` for each item, at most PAGES_AT_ONCE at a time. Each check opens a page with a context of its own, so they
// don't get in each other's way.
async function forEachAtOnce(items, check) {
  const waiting = [...items];
  await Promise.all(Array.from({ length: PAGES_AT_ONCE }, async () => {
    while (waiting.length > 0) await check(waiting.shift());
  }));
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

async function widths(page, name) {
  for (const width of [1440, 768, 390, 360]) {
    await page.setViewportSize({ width, height: 900 });
    await page.waitForTimeout(300);
    const scroll = await page.evaluate(() => document.documentElement.scrollWidth);
    // The page's own clip hides what sticks out from scrollWidth, so each part is measured too.
    // What is inside a table that scrolls by itself is meant to stick out of it; the box around it is not.
    const outside = await page.evaluate(limit => [...document.querySelectorAll('body *')]
      .filter(e => e.getBoundingClientRect().right > limit + 0.5 && !e.parentElement.closest('[data-scroll-table]'))
      .map(e => `${e.tagName.toLowerCase()} "${(e.textContent ?? '').trim().slice(0, 30)}"`)
      .slice(0, 5), width);
    report(`nothing is wider than ${width} px: ${name}`, scroll <= width && outside.length === 0,
      scroll <= width ? outside.join(', ') : `${scroll} px`);
  }
}

// The links into the demo, which are not opened. The header has none: the first section and the end of each page do.
async function demoLinks(page, name) {
  const inHeader = await page.getByRole('banner').getByRole('link', { name: 'Try the demo' }).count();
  report(`no "Try the demo" in the header: ${name}`, inHeader === 0);
  const links = await page.locator('a', { hasText: 'Try the demo' }).evaluateAll(all => all.map(a => a.href));
  report(`every "Try the demo" link is the invite form: ${name}`, links.length > 0 && links.every(l => l === DEMO_LINK), links.join(', '));
}

// The links within the site that name a part of a page: the page they lead to has it.
const anchors = new Set();
async function collectAnchors(page) {
  const found = await page.locator('a[href*="#"]').evaluateAll(all => all
    .filter(a => a.origin === location.origin).map(a => a.pathname + a.hash));
  found.forEach(a => anchors.add(a));
}

// 1. axe. The movie is paused first: the screen then holds still.
for (const colorScheme of ['light', 'dark']) {
  const page = await open('', { colorScheme });
  await page.getByRole('button', { name: 'Pause the movie' }).click();
  await axe(page, `front page, ${colorScheme}`);
  await page.context().close();
  await forEachAtOnce(SUBPAGES, async address => {
    const subpage = await open(address, { colorScheme });
    await axe(subpage, `/${address}, ${colorScheme}`);
    await subpage.context().close();
  });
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

// 4. The demo links, and the header.
await demoLinks(page, 'front page');
await collectAnchors(page);

// The pages are found through the sitemap: the front page links to each, and each answers. The topic pages are in the
// footer's guides, and those must be in the sitemap.
const listed = [...(await (await fetch(new URL('sitemap.xml', SITE))).text()).matchAll(/<loc>([^<]+)<\/loc>/g)]
  .map(match => new URL(match[1]).pathname);
const linked = await page.locator('a[href^="/"]').evaluateAll(all => all.map(a => a.getAttribute('href').split('#')[0]));
const wrong = [];
for (const address of listed.filter(a => a !== '/')) {
  if (!linked.includes(address)) wrong.push(`${address} is not linked`);
  const answer = await fetch(new URL(address, SITE), { redirect: 'manual' });
  await answer.text();
  if (answer.status !== 200) wrong.push(`${address} answers ${answer.status}`);
}
report('the front page links to every page of the sitemap', listed.length > 1 && wrong.length === 0, wrong.join(', '));
const guides = await page.getByRole('navigation', { name: 'Guides' }).locator('a').evaluateAll(all => all.map(a => a.getAttribute('href')));
const unlisted = guides.filter(a => !listed.includes(a));
report('every guide in the footer is in the sitemap', guides.length > 0 && unlisted.length === 0, unlisted.join(', '));

// 5. The copy button.
await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: new URL(SITE).origin });
await page.getByRole('button', { name: 'Copy the commands' }).click();
await page.getByRole('button', { name: 'Copied' }).waitFor({ timeout: 2000 }).catch(() => undefined);
const copied = (await page.evaluate(() => navigator.clipboard.readText())).replaceAll('\r\n', '\n');
report('"Copy the commands" copies the three lines', copied === COMMANDS, copied === COMMANDS ? '' : JSON.stringify(copied));

// 6. The widths, and on the other pages the demo links and the pictures too.
await widths(page, 'front page');
await page.context().close();
await forEachAtOnce(SUBPAGES, async address => {
  const subpage = await open(address);
  await demoLinks(subpage, `/${address}`);
  await collectAnchors(subpage);
  // The pictures are lazy: each is scrolled into view first.
  const pictures = await subpage.locator('main img').all();
  const missing = [];
  for (const picture of pictures) {
    await picture.scrollIntoViewIfNeeded();
    const loaded = await picture.evaluate(async i => {
      await i.decode().catch(() => undefined);
      return i.naturalWidth > 0;
    });
    if (!loaded) missing.push(await picture.getAttribute('src'));
  }
  if (PICTURE_PAGES.includes(address) || pictures.length > 0) {
    report(`the pictures load: /${address}`, pictures.length > 0 && missing.length === 0, missing.join(', '));
  }
  await widths(subpage, `/${address}`);
  await subpage.context().close();
});

const lost = [];
for (const anchor of anchors) {
  const [path_, id] = anchor.split('#');
  const target = await open(path_);
  if (await target.evaluate(name => document.getElementById(name) === null, id)) lost.push(anchor);
  await target.context().close();
}
report('every "#…" link within the site has its target', anchors.size > 0 && lost.length === 0, lost.join(', '));

// 7. Without JavaScript the text is still there.
const plain = await open('', { javaScriptEnabled: false });
report('without JavaScript the text is there: front page', await plain.locator('h1').isVisible());
await plain.context().close();
const plainFeatures = await open('features/', { javaScriptEnabled: false });
report('without JavaScript the text is there: /features/',
  await plainFeatures.getByRole('heading', { name: 'Change database, keep your tables' }).isVisible());
await plainFeatures.context().close();
const plainCopy = await open('copy-tables/', { javaScriptEnabled: false });
report('without JavaScript the text is there: /copy-tables/',
  await plainCopy.locator('h1').isVisible() && await plainCopy.locator('ol').isVisible()
  && await plainCopy.getByRole('heading', { name: 'What works today, and what is still to come' }).isVisible());
await plainCopy.context().close();
const plainGuide = await open('copy-tables-step-by-step/', { javaScriptEnabled: false });
report('without JavaScript the text is there: /copy-tables-step-by-step/',
  await plainGuide.locator('h1').isVisible() && await plainGuide.locator('ol').isVisible());
await plainGuide.context().close();
const plainDatabases = await open('databases/', { javaScriptEnabled: false });
report('without JavaScript the text is there: /databases/',
  await plainDatabases.locator('h1').isVisible() && await plainDatabases.locator('table').isVisible());
await plainDatabases.context().close();
const plainOracle = await open('databases/oracle/', { javaScriptEnabled: false });
report('without JavaScript the text is there: /databases/oracle/',
  await plainOracle.getByRole('heading', { name: 'Still to come' }).isVisible());
await plainOracle.context().close();

// 8.
await browser.close();
report('no browser errors', problems.length === 0, problems.join(' | '));
process.exit(failed ? 1 : 0);

// Checks the demo's start page, against node api.mjs --demo (a production build, so the Content Security Policy
// applies): "Try the demo" keeps the invite code, "See what it does" leads to the website, nothing is wider than the
// window, and the browser reports no errors. One line per check; exit code 1 when one fails. Leaves screenshots in work/.
import { chromium } from 'playwright-core';
import { BROWSER, DEMO_CHECK_PORT, workPath } from './common.mjs';

const CODE = 'video-check-code-123456';
const URL = `http://localhost:${DEMO_CHECK_PORT}/?code=${CODE}`;
const WEBSITE = 'https://mdbnavigator.com/';

const browser = await chromium.launch(BROWSER);
const problems = [];
let failed = false;

function report(name, ok, detail = '') {
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${detail ? ` (${detail})` : ''}`);
  if (!ok) failed = true;
}

async function open(options = {}) {
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 }, ...options });
  const page = await context.newPage();
  page.on('console', m => {
    // The start page asks who is signed in first; the 401 for a visitor is expected.
    if ((m.type() === 'error' || m.type() === 'warning') && !m.text().includes('401')) problems.push(m.text());
  });
  page.on('pageerror', e => problems.push(e.message));
  await page.goto(URL);
  await page.locator('h1').waitFor();
  return page;
}

// A picture of the whole page.
async function screenshot(page, name) {
  await page.locator('main img').evaluate(i => i.decode());
  await page.screenshot({ path: workPath(name), fullPage: true });
}

const page = await open();
await screenshot(page, 'start-page.png');

// Not opened: the website is on the internet.
const website = await page.getByRole('link', { name: 'See what it does' }).getAttribute('href');
report('"See what it does" leads to the website', website === WEBSITE, website ?? 'no link');

await page.getByRole('main').getByRole('link', { name: 'Try the demo' }).click();
await page.waitForURL(/\/demo\?/, { timeout: 5000 }).catch(() => undefined);
const after = new globalThis.URL(page.url());
report('"Try the demo" keeps the code', after.pathname === '/demo' && after.search === `?code=${CODE}`, after.pathname + after.search);
await page.context().close();

const narrow = await open();
for (const width of [1440, 768, 390, 360]) {
  await narrow.setViewportSize({ width, height: 900 });
  await narrow.waitForTimeout(300);
  const scroll = await narrow.evaluate(() => document.documentElement.scrollWidth);
  // The page's own clip hides what sticks out from scrollWidth, so each part is measured too.
  const outside = await narrow.evaluate(limit => [...document.querySelectorAll('body *')]
    .filter(e => e.getBoundingClientRect().right > limit + 0.5)
    .map(e => `${e.tagName.toLowerCase()} "${(e.textContent ?? '').trim().slice(0, 30)}"`)
    .slice(0, 5), width);
  report(`nothing is wider than ${width} px`, scroll <= width && outside.length === 0, scroll <= width ? outside.join(', ') : `${scroll} px`);
}

await narrow.setViewportSize({ width: 390, height: 900 });
await screenshot(narrow, 'start-page-390.png');
await narrow.context().close();

const dark = await open({ colorScheme: 'dark' });
await screenshot(dark, 'start-page-dark.png');
await dark.context().close();

await browser.close();
report('no browser errors', problems.length === 0, problems.join(' | '));
process.exit(failed ? 1 : 0);

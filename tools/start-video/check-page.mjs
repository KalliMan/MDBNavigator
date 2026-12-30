// Checks the public start page, against node api.mjs --demo (a production build, so the Content Security Policy
// applies): the movies and the tour play, the links keep the invite code, nothing is wider than the window, and the
// browser reports no errors. One line per check; exit code 1 when one fails. Leaves screenshots in work/.
import { chromium } from 'playwright-core';
import { BROWSER, DEMO_CHECK_PORT, workPath } from './common.mjs';

const CODE = 'video-check-code-123456';
const URL = `http://localhost:${DEMO_CHECK_PORT}/?code=${CODE}`;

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

// Waits up to `timeout` ms for the video to be as wanted; says how it is otherwise.
async function videoBecomes(video, wanted, timeout) {
  const deadline = Date.now() + timeout;
  for (;;) {
    const state = await video.evaluate(v => ({ src: v.currentSrc.split('/').pop(), paused: v.paused, time: v.currentTime }));
    if (wanted(state)) return { ok: true, detail: '' };
    if (Date.now() > deadline) return { ok: false, detail: JSON.stringify(state) };
    await new Promise(r => setTimeout(r, 100));
  }
}

async function check(name, video, wanted, timeout) {
  const { ok, detail } = await videoBecomes(video, wanted, timeout);
  report(name, ok, detail);
}

// A picture of the whole page. The feature pictures load only when scrolled to, so the page is scrolled to each first.
// The last wait is for the movies' panel, whose colour fades.
async function screenshot(page, name) {
  for (const image of await page.locator('main img').all()) {
    await image.scrollIntoViewIfNeeded();
    await image.evaluate(i => i.decode());
  }
  await page.evaluate(() => window.scrollTo(0, 0));
  await page.waitForTimeout(700);
  await page.screenshot({ path: workPath(name), fullPage: true });
}

const moviesOf = page => page.getByRole('region', { name: 'MDB Navigator at work' });
const playing = file => s => s.src === file && !s.paused && s.time > 0;

const page = await open();
const movies = moviesOf(page);
const movie = movies.locator('video');
await check('the movie plays by itself', movie, s => !s.paused && s.time > 1, 5000);
await screenshot(page, 'start-page.png');

await movies.getByRole('button', { name: 'Convert procedures' }).click();
await check('another movie, chosen while one plays, plays', movie, playing('movie-convert.mp4'), 5000);

// The last movie: the first one follows it.
await movie.evaluate(v => { v.currentTime = v.duration - 0.4; });
await check('after the last movie the first one plays', movie, playing('movie-ai.mp4'), 3000);

await movies.getByRole('button', { name: 'Pause the movie' }).click();
await movies.getByRole('button', { name: 'Copy tables' }).click();
await page.waitForTimeout(1000);
await check('a paused visitor stays paused', movie, s => s.src === 'movie-copy.mp4' && s.paused, 3000);

const tour = page.getByLabel('Two-minute tour of MDB Navigator');
await tour.scrollIntoViewIfNeeded();
const played = await tour.evaluate(async v => {
  v.muted = true;
  await v.play();
  await new Promise(r => setTimeout(r, 2500));
  return { time: v.currentTime, error: v.error?.code ?? null };
});
report('the tour plays', played.error === null && played.time > 1, JSON.stringify(played));

await page.getByRole('main').getByRole('link', { name: 'Try the demo' }).first().click();
await page.waitForURL(/\/demo\?/, { timeout: 5000 }).catch(() => undefined);
const after = new globalThis.URL(page.url());
report('"Try the demo" keeps the code', after.pathname === '/demo' && after.search === `?code=${CODE}`, after.pathname + after.search);
await page.context().close();

const still = await open({ reducedMotion: 'reduce' });
await still.waitForTimeout(2000);
await check('less motion: the movie waits', moviesOf(still).locator('video'), s => s.paused, 0);
await still.context().close();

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
const heights = [];
for (const name of ['Ask AI', 'Copy tables', 'Convert procedures']) {
  await moviesOf(narrow).getByRole('button', { name, exact: true }).click();
  await narrow.waitForTimeout(700);
  heights.push(await narrow.evaluate(() => document.documentElement.scrollHeight));
}
report('at 390 px the page is equally high with each movie', new Set(heights).size === 1, heights.join(', '));
await moviesOf(narrow).getByRole('button', { name: 'Ask AI', exact: true }).click();
await screenshot(narrow, 'start-page-390.png');
await narrow.context().close();

const dark = await open({ colorScheme: 'dark' });
await dark.waitForTimeout(2000);
await screenshot(dark, 'start-page-dark.png');
await dark.context().close();

await browser.close();
report('no browser errors', problems.length === 0, problems.join(' | '));
process.exit(failed ? 1 : 0);

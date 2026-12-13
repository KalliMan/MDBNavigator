// Checks the public start page with the video, against node api.mjs --demo (a production build, so the Content
// Security Policy applies): the video is there, it plays, and the browser reports no errors. Leaves a screenshot in
// work/start-page.png.
import { chromium } from 'playwright-core';
import { BROWSER, DEMO_CHECK_PORT, workPath } from './common.mjs';

const browser = await chromium.launch(BROWSER);
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
const problems = [];
page.on('console', m => {
  // The start page asks who is signed in first; the 401 for a visitor is expected.
  if ((m.type() === 'error' || m.type() === 'warning') && !m.text().includes('401')) problems.push(m.text());
});
await page.goto(`http://localhost:${DEMO_CHECK_PORT}/`);
const video = page.locator('video');
await video.waitFor();
await video.scrollIntoViewIfNeeded();
await page.waitForTimeout(800);
await page.screenshot({ path: workPath('start-page.png') });

const result = await video.evaluate(async v => {
  v.muted = true;
  await v.play();
  await new Promise(r => setTimeout(r, 2500));
  return { src: v.currentSrc, poster: v.poster, played: v.currentTime, duration: v.duration, width: v.videoWidth, height: v.videoHeight, error: v.error?.code ?? null };
});
await browser.close();

console.log(JSON.stringify(result, null, 2));
if (problems.length) console.log('Browser errors:\n' + problems.join('\n'));
const ok = result.error === null && result.played > 1 && problems.length === 0;
console.log(ok ? 'OK: the start page plays the video.' : 'FAILED');
process.exit(ok ? 0 : 1);

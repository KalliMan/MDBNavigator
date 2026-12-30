// Checks of the public topic pages (website/public): what a search engine reads in the HTML, the links, and each page in a
// browser in both themes and at phone width, with axe-core. It needs only a browser. See README.md.
// Exit code 1 when a check fails, 0 otherwise. Screenshots go into out/topics/ (git-ignored).
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const OUT = path.join(HERE, 'out', 'topics');
const PUBLIC = path.resolve(HERE, '..', '..', 'website', 'public');

// Every setting can come from the environment. Without WEBSITE_URL the script serves website/public itself.
const env = (name, fallback) => process.env[name] || fallback;
const BROWSER_CHANNEL = env('A11Y_BROWSER_CHANNEL', 'msedge');
const WEBSITE_URL = env('WEBSITE_URL', '');

// The address the pages name as their own. It is only compared with and rewritten to the server under test: the check
// never contacts it.
const SITE = 'https://mdbnavigator.com';
const DEMO_LINK = 'https://demo.mdbnavigator.com/demo';
const SOURCE_LINK = 'https://github.com/KalliMan/MDBNavigator';
const POLICY = "default-src 'none'; style-src 'self'; img-src 'self'; base-uri 'none'; form-action 'none'";
const TITLE_MAX = 60;
const DESCRIPTION_MAX = 160;
const THEMES = ['light', 'dark'];
const WIDTHS = [1280, 360];
const AT_A_TIME = 4;

const axeSource = fs.readFileSync(path.join(HERE, 'node_modules', 'axe-core', 'axe.min.js'), 'utf8');

fs.rmSync(OUT, { recursive: true, force: true });
fs.mkdirSync(OUT, { recursive: true });

// A page is a folder with an index.html. There is no list of names to forget when a page is added.
const pages = fs.readdirSync(PUBLIC, { withFileTypes: true })
  .filter(entry => entry.isDirectory() && fs.existsSync(path.join(PUBLIC, entry.name, 'index.html')))
  .map(entry => entry.name)
  .sort();

let failures = 0;
// One line each: a message of the browser can have several.
function fail(where, what) {
  failures++;
  console.log(`FAIL ${where}: ${what.replace(/\s+/g, ' ').trim()}`);
}

// --- the server ----------------------------------------------------------------------------------------------------

const TYPES = { '.html': 'text/html; charset=utf-8', '.css': 'text/css', '.png': 'image/png', '.svg': 'image/svg+xml' };

// Serves website/public the way GitHub Pages does: /name/ from name/index.html, and /name redirects to it.
function serve(request, response) {
  const notFound = () => response.writeHead(404, { 'content-type': 'text/plain' }).end('Not found');
  let address;
  let file;
  try {
    address = new URL(request.url, 'http://localhost');
    file = path.join(PUBLIC, decodeURIComponent(address.pathname));
  } catch {
    return notFound();
  }
  // An encoded ".." survives URL's own tidying, so the file's place is checked too.
  if (file !== PUBLIC && !file.startsWith(PUBLIC + path.sep)) return notFound();
  let stat = fs.statSync(file, { throwIfNoEntry: false });
  if (stat?.isDirectory()) {
    const index = path.join(file, 'index.html');
    if (!fs.existsSync(index)) return notFound();
    if (!address.pathname.endsWith('/')) {
      return response.writeHead(301, { location: `${address.pathname}/${address.search}` }).end();
    }
    file = index;
    stat = fs.statSync(file);
  }
  if (!stat?.isFile()) return notFound();
  response.writeHead(200, { 'content-type': TYPES[path.extname(file)] ?? 'application/octet-stream' });
  response.end(fs.readFileSync(file));
}

// --- the HTML ------------------------------------------------------------------------------------------------------

// What the checks need from a page's source. The browser parses it, without running or loading anything of it.
const readHtml = (parser, html) => parser.evaluate(source => {
  const doc = new DOMParser().parseFromString(source, 'text/html');
  const all = (selector, attribute) => [...doc.querySelectorAll(selector)].map(el => el.getAttribute(attribute));
  const meta = name => doc.querySelector(`meta[name="${name}"], meta[property="${name}"]`)?.getAttribute('content') ?? '';
  return {
    title: doc.querySelector('title')?.textContent.trim() ?? '',
    description: meta('description'),
    canonical: all('link[rel="canonical"]', 'href'),
    og: {
      title: meta('og:title'), description: meta('og:description'), url: meta('og:url'), image: meta('og:image'),
      width: meta('og:image:width'), height: meta('og:image:height'),
    },
    twitterCard: meta('twitter:card'),
    policy: all('meta[http-equiv="Content-Security-Policy" i]', 'content'),
    headings: doc.querySelectorAll('h1').length,
    scripts: doc.querySelectorAll('script').length,
    styles: doc.querySelectorAll('style').length,
    styleAttributes: doc.querySelectorAll('[style]').length,
    links: all('a[href]', 'href'),
    resources: [...all('link[href]', 'href'), ...all('img[src]', 'src')],
    ids: all('[id]', 'id'),
  };
}, html);

// The width and height in a PNG's header, or nothing when the file isn't a PNG.
function pngSize(file) {
  if (!fs.existsSync(file)) return undefined;
  const head = fs.readFileSync(file).subarray(0, 24);
  if (head.length < 24 || head.toString('latin1', 1, 4) !== 'PNG') return undefined;
  return { width: head.readUInt32BE(16), height: head.readUInt32BE(20) };
}

function checkPicture(name, og) {
  if (!og.image) return fail(name, 'no og:image');
  const address = URL.parse(og.image);
  if (address?.origin !== SITE) return fail(name, `og:image is not an address on ${SITE}: ${og.image}`);
  const size = pngSize(path.join(PUBLIC, address.pathname));
  if (!size) return fail(name, `og:image is not a PNG file in website/public: ${og.image}`);
  if (og.width !== String(size.width) || og.height !== String(size.height)) {
    fail(name, `og:image is ${size.width}x${size.height}, the page says ${og.width || '?'}x${og.height || '?'}`);
  }
}

function checkHead(name, info, seen) {
  for (const [what, value, max] of [['title', info.title, TITLE_MAX], ['description', info.description, DESCRIPTION_MAX]]) {
    if (!value) fail(name, `no ${what}`);
    else if (value.length > max) fail(name, `${what} has ${value.length} characters, at most ${max}`);
    const other = seen.get(`${what} ${value}`);
    if (value && other) fail(name, `same ${what} as ${other}`);
    seen.set(`${what} ${value}`, name);
  }
  const own = `${SITE}/${name}/`;
  if (info.canonical.length !== 1 || info.canonical[0] !== own) fail(name, `canonical is "${info.canonical.join(', ')}", not ${own}`);
  if (info.og.url !== own) fail(name, `og:url is "${info.og.url}", not ${own}`);
  if (!info.og.title) fail(name, 'no og:title');
  if (!info.og.description) fail(name, 'no og:description');
  if (!info.twitterCard) fail(name, 'no twitter:card');
  checkPicture(name, info.og);
  if (info.policy.length !== 1 || info.policy[0] !== POLICY) fail(name, `the policy is "${info.policy.join(', ')}", not "${POLICY}"`);
  if (info.headings !== 1) fail(name, `${info.headings} h1 elements, not 1`);
  if (info.scripts) fail(name, 'has a <script>');
  if (info.styles) fail(name, 'has a <style>');
  if (info.styleAttributes) fail(name, 'has a style= attribute');
}

async function checkLinks(name, info, base, parser) {
  const own = `${SITE}/${name}/`;
  const required = [...pages.filter(other => other !== name).map(other => `/${other}/`), '/', DEMO_LINK, SOURCE_LINK];
  const links = info.links.map(href => URL.parse(href, own)).filter(Boolean);
  for (const wanted of required) {
    const address = new URL(wanted, own).href;
    if (!links.some(link => link.href === address)) fail(name, `no link to ${wanted}`);
  }
  for (const link of links) {
    if (link.searchParams.has('code')) fail(name, `a link has ?code=: ${link.href}`);
  }

  for (const href of new Set([...info.links, ...info.resources])) {
    const target = URL.parse(href, own);
    if (!target) {
      fail(name, `not an address: ${href}`);
      continue;
    }
    // Links to other sites are never requested.
    if (target.origin !== SITE) continue;
    // The front page belongs to the website itself, which only a running website has.
    if (target.pathname === '/' && !WEBSITE_URL) continue;
    // Without following redirects: an address without its final slash would cost every visitor a second request.
    const answer = await fetch(new URL(target.pathname + target.search, base), { redirect: 'manual' });
    // Read every body: Node's fetch can crash when a server closes a connection with one still unread.
    const body = await answer.text();
    if (answer.status !== 200) {
      fail(name, `${href} answers ${answer.status}`);
    } else if (target.hash.length > 1) {
      const { ids } = await readHtml(parser, body);
      if (!ids.includes(decodeURIComponent(target.hash.slice(1)))) fail(name, `${href}: no element with that id`);
    }
  }
}

// --- the browser ---------------------------------------------------------------------------------------------------

async function checkInBrowser(browser, base, name, theme, width) {
  const where = `${name} (${theme}, ${width}px)`;
  const context = await browser.newContext({ viewport: { width, height: 800 }, colorScheme: theme });
  try {
    // Nothing but the server under test is ever asked, even if a page's policy were wrong. The abort shows as a failure.
    await context.route(url => url.origin !== new URL(base).origin, route => route.abort());
    const page = await context.newPage();
    page.on('console', message => fail(where, `console: ${message.text()}`));
    page.on('pageerror', error => fail(where, `error: ${error.message}`));
    page.on('requestfailed', request => fail(where, `request failed: ${request.url()} ${request.failure()?.errorText}`));

    const answer = await page.goto(new URL(`/${name}/`, base).href, { waitUntil: 'load' });
    if (answer.status() !== 200) fail(where, `the page answers ${answer.status()}`);

    const layout = await page.evaluate(() => ({
      scroll: document.documentElement.scrollWidth,
      client: document.documentElement.clientWidth,
      broken: [...document.images].filter(img => !img.complete || img.naturalWidth === 0).map(img => img.getAttribute('src')),
    }));
    if (layout.scroll > layout.client) fail(where, `the page is ${layout.scroll}px wide in a window of ${layout.client}px`);
    for (const src of layout.broken) fail(where, `image not loaded: ${src}`);

    // Put in with evaluate, which the page's policy doesn't stop.
    await page.evaluate(axeSource);
    const result = await page.evaluate(() => window.axe.run(document, {
      runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'] },
    }));
    for (const violation of result.violations) {
      const targets = violation.nodes.slice(0, 6).map(node => node.target.join(' ')).join(', ');
      fail(where, `axe ${violation.id} x${violation.nodes.length} (${violation.help}): ${targets}`);
    }

    await page.screenshot({ path: path.join(OUT, `${name}-${theme}-${width}.png`), fullPage: true });
  } catch (error) {
    fail(where, error.message);
  } finally {
    await context.close();
  }
}

// --- the run -------------------------------------------------------------------------------------------------------

let server;
let browser;
try {
  if (pages.length < 4) fail('website/public', `${pages.length} pages with an index.html, at least 4 expected`);

  let base = WEBSITE_URL;
  if (!base) {
    server = http.createServer(serve);
    await new Promise((resolve, reject) => server.once('error', reject).listen(0, '127.0.0.1', resolve));
    base = `http://127.0.0.1:${server.address().port}/`;
  }

  browser = await chromium.launch({ channel: BROWSER_CHANNEL, headless: true });
  const parser = await browser.newPage();
  const seen = new Map();
  for (const name of pages) {
    const answer = await fetch(new URL(`/${name}/`, base));
    if (!answer.ok) {
      fail(name, `the page answers ${answer.status}`);
      continue;
    }
    const info = await readHtml(parser, await answer.text());
    checkHead(name, info, seen);
    await checkLinks(name, info, base, parser);
  }
  await parser.close();

  const jobs = pages.flatMap(name => THEMES.flatMap(theme => WIDTHS.map(width => [name, theme, width])));
  const worker = async () => {
    for (let job = jobs.shift(); job; job = jobs.shift()) await checkInBrowser(browser, base, ...job);
  };
  await Promise.all(Array.from({ length: AT_A_TIME }, worker));
} catch (error) {
  fail('check', error.cause ? `${error.message}: ${error.cause.message}` : error.message);
} finally {
  await browser?.close();
  server?.closeAllConnections();
  server?.close();
}

console.log(`\n${pages.length} pages, ${failures} failures. Pictures: ${OUT}`);
process.exitCode = failures ? 1 : 0;

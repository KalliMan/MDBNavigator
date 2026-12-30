// The last part of "npm run build": writes each page's text into its own HTML file, so that search engines and link
// previews read it without running a script. The browser then takes the same page over (src/client.tsx).
import fs from 'node:fs';
import { renderPages, SITE } from './dist-server/server.js';

// A <meta> tag, because GitHub Pages can't send headers. Not in index.html: Vite's dev server needs scripts of its own.
const POLICY = "default-src 'self'; img-src 'self' data:; object-src 'none'; frame-src 'none'; base-uri 'self'; form-action 'none'";

const dist = new URL('dist/', import.meta.url);
const template = fs.readFileSync(new URL('index.html', dist), 'utf8');
for (const mark of ['<!--head-->', '<!--page-->']) {
  if (template.split(mark).length !== 2) throw new Error(`dist/index.html must have ${mark} exactly once.`);
}

const pages = renderPages();
for (const { path, head, body } of pages) {
  const file = new URL(`.${path}${path.endsWith('/') ? 'index.html' : ''}`, dist);
  fs.mkdirSync(new URL('.', file), { recursive: true });
  // Functions as replacements: in a replacement text a "$" has a meaning of its own.
  fs.writeFileSync(file, template
    .replace('<!--head-->', () => `<meta http-equiv="Content-Security-Policy" content="${POLICY}" />${head}`)
    .replace('<!--page-->', () => body));
}

// The topic pages are finished HTML in public/, one folder each. Vite has copied them already; the sitemap needs them too.
const topics = fs.readdirSync(new URL('public/', import.meta.url), { withFileTypes: true })
  .filter(entry => entry.isDirectory() && fs.existsSync(new URL(`public/${entry.name}/index.html`, import.meta.url)))
  .map(entry => `/${entry.name}/`);

const urls = [...pages.filter(page => page.listed).map(page => page.path), ...topics]
  .map(path => `  <url>\n    <loc>${SITE}${path}</loc>\n  </url>\n`);
fs.writeFileSync(new URL('sitemap.xml', dist), `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${urls.join('')}</urlset>
`);
fs.rmSync(new URL('dist-server/', import.meta.url), { recursive: true, force: true });

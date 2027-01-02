// Writes THIRD-PARTY-NOTICES.txt: the packages inside the app's image, with their licences. See README.md.
//   node tools/third-party-notices/make.mjs [--check] <publish folder of the API>
import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, '../..');
const UI = join(ROOT, 'mdb-navigator-ui');
const TARGET = join(ROOT, 'THIRD-PARTY-NOTICES.txt');

// CLAUDE.md, "Licences": permissive ones only. Another one ends the script: it is the owner's to decide.
const ALLOWED = ['MIT', 'Apache-2.0', 'BSD-2-Clause', 'BSD-3-Clause', 'ISC', '0BSD', 'PostgreSQL'];
// The standard texts, for packages that name their licence and bring no file. Another licence needs its text here first.
const STANDARD_TEXTS = {
  'MIT': join(HERE, 'MIT.txt'),
  'Apache-2.0': join(ROOT, 'LICENSE'),
  'PostgreSQL': join(HERE, 'PostgreSQL.txt'),
  'BSD-3-Clause': join(HERE, 'BSD-3-Clause.txt'),
};
// Not open source. Allowed by name, not by licence, so that no other package slips through: the owner's exception
// (docs/specs/oracle.md, decision 3). files: what has to go with it.
const BY_NAME = {
  'Oracle.ManagedDataAccess.Core': {
    licence: 'Oracle Free Distribution, Hosting, and Use Terms and Conditions 1.0 (not open source)',
    files: ['LICENSE.txt', 'info.txt'],
  },
};
// In the built CSS (its base styles), but never a module of its own that Vite could name.
const ALSO_IN_UI = ['tailwindcss'];
// A package can bring the notices of others inside it too (Monaco, Microsoft's packages).
const NOTICE_FILE = /^(licen[cs]e|notice|copying|third-?party-?notices?)([.-].*)?$/i;

const args = process.argv.slice(2);
const isCheck = args.includes('--check');
const publishFolder = args.find(arg => !arg.startsWith('--'));
if (!publishFolder || !existsSync(join(publishFolder, 'MDBNavigator.API.deps.json'))) {
  fail('Give the folder that the API was published to: node tools/third-party-notices/make.mjs [--check] <folder>');
}

const packages = [...dotnetPackages(), ...await uiPackages()].sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0));
const refused = packages.filter(p => !(p.name in BY_NAME) && !isAllowed(p.licence));
if (refused.length > 0) {
  fail(`Not under an allowed licence: ${refused.map(p => `${p.name} (${p.licence ?? 'none found'})`).join(', ')}`);
}

const text = render(packages);
if (!isCheck) {
  writeFileSync(TARGET, text);
  console.log(`${packages.length} packages written to THIRD-PARTY-NOTICES.txt.`);
} else {
  const current = existsSync(TARGET) ? unixLines(readFileSync(TARGET, 'utf8')) : '';
  if (current !== text) {
    const differs = differences(current, text);
    fail(`THIRD-PARTY-NOTICES.txt is not up to date${differs ? `: ${differs}` : ' (a licence text changed)'}. Run tools/third-party-notices/make.mjs and commit the file.`);
  }
  console.log(`ok: ${packages.length} packages, THIRD-PARTY-NOTICES.txt is up to date.`);
}

function fail(message) {
  console.error(message);
  process.exit(1);
}

function unixLines(value) {
  return value.replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n');
}

// "A OR B": one allowed name is enough.
function isAllowed(licence) {
  return typeof licence === 'string' && licence.replace(/[()]/g, '').split(/\s+OR\s+/).some(name => ALLOWED.includes(name));
}

function noticeFiles(folder) {
  return readdirSync(folder, { withFileTypes: true })
    .filter(entry => entry.isFile() && NOTICE_FILE.test(entry.name))
    .map(entry => entry.name)
    .sort()
    .map(name => unixLines(readFileSync(join(folder, name), 'utf8')).trim());
}

function requiredFiles(folder, name, files) {
  return files.map(file => {
    const path = join(folder, file);
    if (!existsSync(path)) fail(`${name} has no ${file}, which has to go with it (BY_NAME).`);
    return unixLines(readFileSync(path, 'utf8')).trim();
  });
}

// What the API ships: the packages of its deps.json, looked up in the NuGet folder of this machine.
function dotnetPackages() {
  const { libraries } = JSON.parse(readFileSync(join(publishFolder, 'MDBNavigator.API.deps.json'), 'utf8'));
  const nuget = process.env.NUGET_PACKAGES || join(homedir(), '.nuget', 'packages');
  return Object.entries(libraries).filter(([, library]) => library.type === 'package').map(([key]) => {
    const [name, version] = key.split('/');
    const folder = join(nuget, name.toLowerCase(), version.toLowerCase());
    const nuspec = readFileSync(join(folder, `${name.toLowerCase()}.nuspec`), 'utf8');
    const element = tag => nuspec.match(new RegExp(`<${tag}(?:\\s[^>]*)?>([^<]*)</${tag}>`))?.[1].trim();
    const byName = BY_NAME[name];
    return {
      name,
      licence: byName?.licence ?? nuspec.match(/<license type="expression">([^<]+)</)?.[1].trim(),
      copyright: unescapeXml(element('copyright') || element('authors') || ''),
      texts: byName ? requiredFiles(folder, name, byName.files) : noticeFiles(folder),
    };
  });
}

function unescapeXml(value) {
  return value.replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&amp;/g, '&');
}

// What the UI ships: the packages whose files Vite puts into the bundle and its workers. The dependencies in package.json
// don't tell: they have build tools among them, and packages bring others that the browser never gets.
async function uiPackages() {
  const { build } = await import(pathToFileURL(join(UI, 'node_modules/vite/dist/node/index.js')).href);
  const folders = new Set(ALSO_IN_UI.map(name => join(UI, 'node_modules', name)));
  const collect = () => ({
    name: 'collect-packages',
    generateBundle(_, bundle) {
      for (const chunk of Object.values(bundle)) {
        for (const id of chunk.type === 'chunk' ? Object.keys(chunk.modules) : []) {
          const folder = packageFolder(id);
          if (folder) folders.add(folder);
        }
      }
    },
  });
  // Vite looks for its config, and Tailwind for the classes in use, from the current folder.
  process.chdir(UI);
  await build({ root: UI, logLevel: 'error', build: { write: false }, plugins: [collect()], worker: { plugins: () => [collect()] } });
  return [...folders].map(folder => {
    const { name, license, licenses, author } = JSON.parse(readFileSync(join(folder, 'package.json'), 'utf8'));
    return {
      name,
      licence: typeof license === 'string' ? license : license?.type ?? licenses?.map(l => l.type).join(' OR '),
      copyright: typeof author === 'string' ? author : author?.name ?? '',
      texts: noticeFiles(folder),
    };
  }).filter((p, i, all) => all.findIndex(other => other.name === p.name) === i);
}

// "…/node_modules/@scope/name/dist/x.js?worker" → "…/node_modules/@scope/name"; null for the UI's own files.
function packageFolder(id) {
  const path = id.replaceAll('\\', '/').replace(/^[^A-Za-z/]*/, '').split('?')[0];
  const at = path.lastIndexOf('/node_modules/');
  if (at < 0) return null;
  const parts = path.slice(at + '/node_modules/'.length).split('/');
  return path.slice(0, at) + '/node_modules/' + parts.slice(0, parts[0].startsWith('@') ? 2 : 1).join('/');
}

// Without versions, so that an update makes the file old only when a licence changed. Many packages have the same text, so
// each text stands once, with a number.
function render(all) {
  const texts = [];
  const numberOf = value => {
    if (!texts.includes(value)) texts.push(value);
    return texts.indexOf(value) + 1;
  };
  const blocks = all.map(p => {
    let own = p.texts;
    if (own.length === 0) {
      const name = p.licence.replace(/[()]/g, '').split(/\s+OR\s+/).find(l => STANDARD_TEXTS[l]);
      if (!name) fail(`${p.name} has no licence file, and there is no standard text for ${p.licence} (STANDARD_TEXTS).`);
      own = [unixLines(readFileSync(STANDARD_TEXTS[name], 'utf8')).trim()];
    }
    return [p.name, `  Licence: ${p.licence}`, ...(p.copyright ? [`  By: ${p.copyright}`] : []), `  Text: ${own.map(numberOf).join(', ')}`].join('\n');
  });
  const line = '='.repeat(80);
  return [
    'MDBNavigator contains the packages below. Each is under its own licence; the numbers name the texts after the list.',
    'Made by tools/third-party-notices; don\'t edit it by hand. An image built without Oracle support doesn\'t contain Oracle.ManagedDataAccess.Core.',
    '', blocks.join('\n\n'), '',
    ...texts.flatMap((value, i) => [line, `Text ${i + 1}`, line, '', value, '']),
  ].join('\n');
}

// The packages that are in only one of the two files, or have another licence there.
function differences(before, after) {
  const list = value => new Map([...value.matchAll(/^(\S+)\n {2}Licence: (.+)$/gm)].map(match => [match[1], match[2]]));
  const [a, b] = [list(before), list(after)];
  return [...new Set([...a.keys(), ...b.keys()])].filter(name => a.get(name) !== b.get(name)).join(', ');
}

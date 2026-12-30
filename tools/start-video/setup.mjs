// Before the take, not filmed: the throwaway account and the three sample database connections, saved with remembered
// passwords so the take connects with two clicks each. Leaves work/state.json (the signed-in browser) for record.mjs.
// Safe to run again.
//   node setup.mjs             all three connections
//   node setup.mjs postgres    only the named ones (postgres, mssql, mariadb): the accessibility scan needs the account
//                              and one database
//   node setup.mjs movies     the short movies' own account and connections; leaves work/state-movies.json (movies.mjs)
import { chromium } from 'playwright-core';
import {
  ACCOUNT, BASE, BROWSER, CONNECTIONS, HOST, MOVIE_ACCOUNT, MOVIE_CONNECTIONS, MOVIE_VIEW, VIEW, workPath,
} from './common.mjs';

const movies = process.argv[2] === 'movies';
const account = movies ? MOVIE_ACCOUNT : ACCOUNT;
const connections = movies ? MOVIE_CONNECTIONS : CONNECTIONS;

const browser = await chromium.launch(BROWSER);
const context = await browser.newContext({ viewport: movies ? MOVIE_VIEW : VIEW });
const page = await context.newPage();

// Create the account; when it exists already, sign in instead.
await page.goto(`${BASE}/register`);
await page.getByLabel('Email').fill(account.email);
await page.getByLabel('Password', { exact: true }).fill(account.password);
await page.getByLabel('Repeat password').fill(account.password);
await page.getByRole('button', { name: 'Create account' }).click();
await page.waitForTimeout(2500);
if (page.url().includes('/register')) {
  await page.goto(`${BASE}/login`);
  await page.getByLabel('Email').fill(account.email);
  await page.getByLabel('Password', { exact: true }).fill(account.password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await page.waitForTimeout(2500);
}

// Connects once and saves the connection; one saved with this name already is filled in again.
async function saveConnection({ name, serverType, color, db }) {
  const host = page.getByLabel('Host', { exact: true });
  // The connect dialog opens by itself on an empty workspace.
  if (!(await host.isVisible().catch(() => false))) await page.getByRole('button', { name: 'New connection' }).click();
  await host.waitFor();
  const dialog = page.locator('form').filter({ has: host });
  await dialog.getByText('Loading…').waitFor({ state: 'hidden' });
  const entry = dialog.locator('button[aria-pressed]', { hasText: name });
  await (await entry.count() ? entry : dialog.locator('button[aria-pressed]', { hasText: 'New connection' })).first().click();

  // The server type first: choosing it sets the port and the encryption choices.
  await dialog.getByLabel('Server type').selectOption({ label: serverType });
  await dialog.getByLabel('Name').fill(name);
  await host.fill(HOST);
  await dialog.getByLabel('Port', { exact: true }).fill(String(db.port));
  await dialog.getByLabel('Database').fill(db.database);
  await dialog.getByLabel('User', { exact: true }).fill(db.user);
  await dialog.getByLabel('Password', { exact: true }).fill(db.password);
  await dialog.getByRole('button', { name: color }).click();
  const save = dialog.getByRole('checkbox', { name: /^Save (this connection|changes to this connection)$/ });
  if (!(await save.isChecked())) await save.click();
  const remember = dialog.getByRole('checkbox', { name: 'Remember password' });
  if (!(await remember.isChecked())) await remember.click();
  await dialog.getByRole('button', { name: 'Connect', exact: true }).click();
  // Saved after the connect: the notice says it is done.
  await page.getByText(`Saved "${name}".`).waitFor({ timeout: 60000 });
  console.log(`Saved "${name}".`);
}

// PostgreSQL last: the dialog opens on the connection used last, and the take starts with PostgreSQL.
const names = process.argv.slice(movies ? 3 : 2);
if (names.some(n => !(n in connections))) throw new Error(`Unknown server: ${names.join(' ')}. Known: ${Object.keys(connections).join(', ')}.`);
const saved = ['mssql', 'mariadb', 'postgres'].filter(n => n in connections && (names.length === 0 || names.includes(n)));
for (const name of saved) await saveConnection(connections[name]);
await page.waitForTimeout(500);

// The app keeps the open workspace in localStorage (1.13), which the state file would carry to record.mjs: its page
// would then open with these connections instead of the connect dialog the take starts on.
await page.evaluate(() => Object.keys(localStorage)
  .filter(k => k.startsWith('mdbnav.workspace.'))
  .forEach(k => localStorage.removeItem(k)));
await context.storageState({ path: workPath(movies ? 'state-movies.json' : 'state.json') });
await browser.close();
console.log(`Signed in as ${account.email} with ${saved.length === 1 ? 'the connection' : `the ${saved.length} connections`} saved.`);

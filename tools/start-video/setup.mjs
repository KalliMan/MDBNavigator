// Before the take, not filmed: the throwaway account and the sample database connection, saved with a remembered
// password so a fresh page opens on the connect dialog with it picked. Leaves work/state.json (the signed-in browser)
// for record.mjs. Safe to run again.
import { chromium } from 'playwright-core';
import { ACCOUNT, BASE, BROWSER, CONNECTION_COLOR, CONNECTION_NAME, DB, VIEW, workPath } from './common.mjs';

const browser = await chromium.launch(BROWSER);
const context = await browser.newContext({ viewport: VIEW });
const page = await context.newPage();

// Create the account; when it exists already, sign in instead.
await page.goto(`${BASE}/register`);
await page.getByLabel('Email').fill(ACCOUNT.email);
await page.getByLabel('Password', { exact: true }).fill(ACCOUNT.password);
await page.getByLabel('Repeat password').fill(ACCOUNT.password);
await page.getByRole('button', { name: 'Create account' }).click();
await page.waitForTimeout(2500);
if (page.url().includes('/register')) {
  await page.goto(`${BASE}/login`);
  await page.getByLabel('Email').fill(ACCOUNT.email);
  await page.getByLabel('Password', { exact: true }).fill(ACCOUNT.password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await page.waitForTimeout(2500);
}

// The connect dialog opens by itself on an empty workspace; a saved connection with this name is reused.
const host = page.getByLabel('Host', { exact: true });
if (!(await host.isVisible().catch(() => false))) await page.getByRole('button', { name: 'New connection' }).click();
await host.waitFor();
if (await page.getByText(CONNECTION_NAME).first().isVisible().catch(() => false)) {
  await page.getByText(CONNECTION_NAME).first().click();
}
await page.getByLabel('Name').fill(CONNECTION_NAME);
await host.fill('localhost');
await page.getByLabel('Port', { exact: true }).fill(String(DB.port));
await page.getByLabel('Database').fill(DB.database);
await page.getByLabel('User', { exact: true }).fill(DB.user);
await page.getByLabel('Password', { exact: true }).fill(DB.password);
await page.getByRole('button', { name: CONNECTION_COLOR }).click();
const save = page.getByRole('checkbox', { name: /^Save (this connection|changes to this connection)$/ });
if (!(await save.isChecked())) await save.click();
const remember = page.getByRole('checkbox', { name: 'Remember password' });
if (!(await remember.isChecked())) await remember.click();
await page.getByRole('button', { name: 'Connect', exact: true }).click();
await page.getByText('Databases', { exact: true }).waitFor({ timeout: 30000 });

await context.storageState({ path: workPath('state.json') });
await browser.close();
console.log(`Signed in as ${ACCOUNT.email} with "${CONNECTION_NAME}" saved.`);

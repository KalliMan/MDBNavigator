// Runs the API built by build.mjs. Stop it with Ctrl+C.
//   node api.mjs          for the take: port 5199, sign-in with accounts, no email or CAPTCHA, its own SQLite in work/
//   node api.mjs --standin the same as the first, with standin.mjs in place of an AI service: for trying the scripts
//   node api.mjs --demo   for check-page.mjs: port 5198 with the demo on, so the public start page shows
//
// Production in both: the owner's user secrets (real SMTP, CAPTCHA keys, providers) load only in Development.
import crypto from 'node:crypto';
import fs from 'node:fs';
import { spawn, spawnSync } from 'node:child_process';
import path from 'node:path';
import { BUILD, DB, DEMO_CHECK_PORT, HOST, RECORD_PORT, REPO, workPath } from './common.mjs';

const demo = process.argv.includes('--demo');
const standin = process.argv.includes('--standin');
const dll = path.join(BUILD, 'MDBNavigator.API.dll');
if (!fs.existsSync(dll)) throw new Error('No build yet: run node build.mjs first.');

// A fixed key, so the connection's remembered password still opens after a restart.
const keyFile = workPath('password-key.txt');
if (!fs.existsSync(keyFile)) fs.writeFileSync(keyFile, crypto.randomBytes(32).toString('base64'));

const port = demo ? DEMO_CHECK_PORT : RECORD_PORT;
const env = {
  ...process.env,
  ASPNETCORE_ENVIRONMENT: 'Production',
  ASPNETCORE_URLS: `http://localhost:${port}`,
  ConnectionStrings__AppDb: `Data Source=${workPath(demo ? 'demo-check.db' : 'app.db')}`,
  Auth__Mode: 'Accounts',
  Auth__SignUp: 'Open',
  Captcha__Provider: 'None',
  // Production with open sign-up blocks local addresses; like the public demo, allow the sample databases alone.
  ConnectionGuard__Mode: 'AllowList',
  ConnectionGuard__Allow__0: HOST,
  // What the accessibility scan (tools/a11y-scan) types by default.
  ConnectionGuard__Allow__1: 'localhost',
  SavedConnections__PasswordKey: fs.readFileSync(keyFile, 'utf8').trim(),
};

if (demo) {
  // The demo needs email delivery and an invite code to start; nothing is sent just by showing the start page.
  Object.assign(env, {
    Email__Delivery: 'Smtp', Email__FromAddress: 'test@example.test', Email__FrontendBaseUrl: `http://localhost:${port}`,
    Email__Smtp__Host: '127.0.0.1', Email__Smtp__Port: '2525',
    Demo__Enabled: 'true', Demo__InviteCodes__0__Name: 'Test', Demo__InviteCodes__0__Code: 'video-check-code-123456',
    Demo__OwnerEmail: 'owner@example.test', Demo__ContactEmail: 'support@example.test',
    Demo__Connection__ServerName: HOST, Demo__Connection__Port: String(DB.port),
    Demo__Connection__UserName: DB.user, Demo__Connection__Password: DB.password, Demo__Connection__DatabaseName: DB.database,
    // Without a provider the page would show one movie of three. Nothing is sent to it: the address is a closed port.
    Assistant__Providers__0__Name: 'Check',
    Assistant__Providers__0__BaseUrl: 'http://127.0.0.1:9/v1',
    Assistant__Providers__0__Model: 'none',
  });
} else {
  Object.assign(env, {
    Email__Delivery: 'None',
    // The default limit (100,000) is reached in about a quarter of a second on this machine, before the pointer can
    // press Stop; with a million the rows are still streaming in when it does. (The public demo stops each run at 50,000.)
    QueryExecution__MaxRowsPerResultSet: '1000000',
    ...assistantSettings(),
  });
}

// The Ask AI scene needs a real AI service. Its settings (address, model, key) are the API project's user secrets,
// which Production doesn't load: they are read here and handed to this one process, never written anywhere.
function assistantSettings() {
  // The stand-in's own name, which the dialogs show, so a trial can't be taken for a real take. Never give it a real
  // service's name.
  if (standin) {
    return {
      Assistant__Providers__0__Name: 'Stand-in (not an AI)',
      Assistant__Providers__0__BaseUrl: 'http://127.0.0.1:5197/v1',
      Assistant__Providers__0__Model: 'stand-in',
    };
  }
  const project = path.join(REPO, 'src', 'MDBNavigator.API');
  const list = spawnSync('dotnet', ['user-secrets', 'list', '--project', project], { encoding: 'utf8' });
  const settings = {};
  for (const line of (list.stdout ?? '').split(/\r?\n/)) {
    const match = /^(Assistant:Providers:\d+:\w+) = (.*)$/.exec(line);
    if (match) settings[match[1].replaceAll(':', '__')] = match[2];
  }
  if (Object.keys(settings).length === 0) {
    console.log('No Assistant:Providers in the user secrets: the take\'s Ask AI scene will fail (README, "What it needs").');
  } else {
    // As the public demo sets it: answers in two or three seconds.
    settings.Assistant__Providers__0__ReasoningEffort ??= 'low';
  }
  return settings;
}

console.log(`API on http://localhost:${port}${demo ? ' (demo on)' : ''}. Ctrl+C stops it.`);
const child = spawn('dotnet', [dll], { cwd: BUILD, env, stdio: 'inherit' });
child.on('exit', code => process.exit(code ?? 0));

// Settings shared by the start-video scripts. Everything they produce goes into work/ (git-ignored).
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

export const HERE = path.dirname(fileURLToPath(import.meta.url));
export const REPO = path.resolve(HERE, '..', '..');
export const WORK = path.join(HERE, 'work');
export const BUILD = path.join(WORK, 'build');           // the API with the UI in wwwroot (Visual Studio locks bin/)
export const UI = path.join(REPO, 'mdb-navigator-ui');
export const START_MEDIA = path.join(REPO, 'website', 'public', 'start');   // the website's pictures and videos

// The recording API runs on 5199, the demo-mode check on 5198: never 3000-3002, which the owner's VS and Vite use.
export const RECORD_PORT = 5199;
export const DEMO_CHECK_PORT = 5198;
export const BASE = `http://localhost:${RECORD_PORT}`;

// Where the sample databases listen. Not "localhost": that is tried as ::1 first, where the containers don't listen,
// and every connection the app opens would wait two seconds for it before it goes to 127.0.0.1.
export const HOST = '127.0.0.1';

// The sample databases: the same images as the Compose try-out (docker/sample-db, sample-db-mssql, sample-db-mysql),
// under names and ports of their own so they never touch the Compose stack's containers, volumes or images.
export const DB = {
  image: 'mdbnav-video-sample-db:local',
  container: 'mdbnav-video-db',
  port: 55432,
  database: 'pagila',
  user: 'demo_reader',            // the demo's read-only role: the PostgreSQL scenes only read
  password: 'demo-reader',
};
// SQL Server and MariaDB as the user sample, who may write: the take imports a file, edits rows and copies a table
// there, which the public demo's read-only guests can't.
export const MSSQL = {
  image: 'mdbnav-video-sample-db-mssql:local',
  container: 'mdbnav-video-mssql',
  port: 41433,                    // below 49152: Windows reserves changing blocks of the ports above it
  database: 'sakila',
  user: 'sample',
  password: 'sample',
  saPassword: 'Video-sa-password-1',   // this machine only, as the port is
};
export const MARIADB = {
  image: 'mdbnav-video-sample-db-mariadb:local',
  container: 'mdbnav-video-mariadb',
  port: 53307,
  database: 'sakila',
  user: 'sample',
  password: 'sample',
  rootPassword: 'Video-root-password-1',
};

// The throwaway account the take is signed in with; its address shows in the top bar.
export const ACCOUNT = { email: 'alex@example.com', password: 'video-password-123' };

// The saved connections, in the order the take opens them. The names say which server each is: that the app works
// with all three is the take's point. serverType is the connect dialog's option text.
export const CONNECTIONS = {
  postgres: { name: 'PostgreSQL (Pagila)', serverType: 'PostgreSQL', color: '#7c3aed', db: DB },
  mssql: { name: 'SQL Server (Sakila)', serverType: 'MS SQL Server', color: '#0284c7', db: MSSQL },
  mariadb: { name: 'MariaDB (Sakila)', serverType: 'MySQL / MariaDB', color: '#ea580c', db: MARIADB },
};

// The three short movies (movies.mjs). An account of their own, because the connect dialog lists all saved
// connections, and the tour shows that list.
export const MOVIE_ACCOUNT = { email: 'alex@example.org', password: 'video-password-123' };
export const MOVIE_DATABASE = 'pagila_copy';              // the copy movie's empty target on SQL Server
export const MOVIE_CONNECTIONS = {
  postgres: { name: 'PostgreSQL', serverType: 'PostgreSQL', color: '#7c3aed', db: { ...DB, user: 'sample', password: 'sample' } },
  mssql: { name: 'SQL Server', serverType: 'MS SQL Server', color: '#0284c7', db: MSSQL },
};
export const MOVIE_VIEW = { width: 1440, height: 810 };   // smaller than the tour: the text stays readable in a page's column

// The browser: 1536×864 CSS pixels. The DevTools screencast delivers frames at this size whatever the device scale
// (a larger scale doesn't give larger frames). 1.25 is what the first take used: keep it so a new take looks the same.
export const VIEW = { width: 1536, height: 864 };
export const DEVICE_SCALE = 1.25;
export const BROWSER = { channel: process.env.BROWSER_CHANNEL ?? 'msedge', headless: true };

export function workPath(...parts) {
  fs.mkdirSync(WORK, { recursive: true });
  return path.join(WORK, ...parts);
}

// ffmpeg: $FFMPEG, else the one on PATH, else winget's package folder (winget's PATH link needs a new shell).
export function ffmpeg(tool = 'ffmpeg') {
  const env = process.env[tool.toUpperCase()];
  if (env) return env;
  if (spawnSync(tool, ['-version'], { stdio: 'ignore' }).status === 0) return tool;
  const packages = path.join(os.homedir(), 'AppData', 'Local', 'Microsoft', 'WinGet', 'Packages');
  if (fs.existsSync(packages)) {
    for (const dir of fs.readdirSync(packages).filter(d => d.startsWith('Gyan.FFmpeg'))) {
      for (const build of fs.readdirSync(path.join(packages, dir))) {
        const exe = path.join(packages, dir, build, 'bin', `${tool}.exe`);
        if (fs.existsSync(exe)) return exe;
      }
    }
  }
  throw new Error(`${tool} not found: install it (winget install Gyan.FFmpeg) or set ${tool.toUpperCase()}.`);
}

// Runs a program (an .exe, no shell) and stops the script when it fails.
export function run(command, args, options = {}) {
  const result = spawnSync(command, args, { stdio: 'inherit', ...options });
  if (result.status !== 0) throw new Error(`${command} ${args.join(' ')} failed (${result.status ?? result.error})`);
  return result;
}

// Runs a whole command line in a shell: needed for npm, which is a .cmd script on Windows.
export function shell(commandLine, options = {}) {
  const result = spawnSync(commandLine, { stdio: 'inherit', shell: true, ...options });
  if (result.status !== 0) throw new Error(`${commandLine} failed (${result.status ?? result.error})`);
  return result;
}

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
export const START_MEDIA = path.join(UI, 'public', 'start');

// The recording API runs on 5199, the demo-mode check on 5198: never 3000-3002, which the owner's VS and Vite use.
export const RECORD_PORT = 5199;
export const DEMO_CHECK_PORT = 5198;
export const BASE = `http://localhost:${RECORD_PORT}`;

// The sample database: the same image as the Compose try-out (docker/sample-db), under names of its own so it never
// touches the Compose stack's container, volume or image.
export const DB = {
  image: 'mdbnav-video-sample-db:local',
  container: 'mdbnav-video-db',
  port: 55432,
  database: 'pagila',
  user: 'demo_reader',            // the demo's read-only role, so the take shows what visitors get
  password: 'demo-reader',
};

// The throwaway account the take is signed in with; its address shows in the top bar.
export const ACCOUNT = { email: 'alex@example.com', password: 'video-password-123' };
export const CONNECTION_NAME = 'Sample database (Pagila)';   // as the demo names it
export const CONNECTION_COLOR = '#7c3aed';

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

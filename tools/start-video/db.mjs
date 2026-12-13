// The sample database for the take: Pagila plus demo.measurements (a million rows) and the read-only demo_reader.
//   node db.mjs up      builds the image from docker/sample-db and starts the container (or starts it again)
//   node db.mjs down    removes the container
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { DB, REPO, run } from './common.mjs';

const command = process.argv[2];
const exists = spawnSync('docker', ['container', 'inspect', DB.container], { stdio: 'ignore' }).status === 0;

if (command === 'up') {
  if (exists) {
    run('docker', ['start', DB.container]);
  } else {
    run('docker', ['build', '-t', DB.image, path.join(REPO, 'docker', 'sample-db')]);
    run('docker', ['run', '-d', '--name', DB.container, '-p', `127.0.0.1:${DB.port}:5432`,
      '-e', 'POSTGRES_USER=sample', '-e', 'POSTGRES_PASSWORD=sample', '-e', `POSTGRES_DB=${DB.database}`,
      '-e', `DEMO_READER_PASSWORD=${DB.password}`, DB.image]);
  }
  // Ready only once the init scripts have loaded the data: they run before PostgreSQL accepts TCP connections.
  for (let i = 0; i < 120; i++) {
    const ready = spawnSync('docker', ['exec', DB.container, 'pg_isready', '-h', '127.0.0.1', '-U', 'sample', '-d', DB.database], { stdio: 'ignore' });
    if (ready.status === 0) { console.log(`Sample database ready on 127.0.0.1:${DB.port}.`); process.exit(0); }
    await new Promise(r => setTimeout(r, 1000));
  }
  throw new Error('The sample database did not become ready in two minutes.');
} else if (command === 'down') {
  if (exists) run('docker', ['rm', '-f', DB.container]);
} else {
  console.log('Usage: node db.mjs up|down');
  process.exit(1);
}

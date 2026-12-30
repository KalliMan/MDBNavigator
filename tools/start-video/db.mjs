// The sample databases for the take: PostgreSQL with Pagila, SQL Server and MariaDB with Sakila, each with
// demo.measurements (a million rows).
//   node db.mjs up      builds the images from docker/sample-db* and starts the containers (or starts them again)
//   node db.mjs up postgres    only the named ones (postgres, mssql, mariadb): the accessibility scan needs one
//   node db.mjs reset   puts back what a take changed (the imported table, the copied table, the edited rows)
//   node db.mjs movies  the data of the short movies (movies.mjs): the copy's empty target and the procedure to convert
//   node db.mjs down    removes the containers
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { DB, MARIADB, MOVIE_DATABASE, MSSQL, REPO, run } from './common.mjs';

const command = process.argv[2];
// Which servers "up" is about: the names given, or all three.
const all = ['postgres', 'mssql', 'mariadb'];
const names = process.argv.slice(3);
if (names.some(n => !all.includes(n))) throw new Error(`Unknown server: ${names.join(' ')}. Known: ${all.join(', ')}.`);
const wanted = name => names.length === 0 || names.includes(name);
const exists = name => spawnSync('docker', ['container', 'inspect', name], { stdio: 'ignore' }).status === 0;
const quiet = (...args) => spawnSync('docker', args, { stdio: 'ignore' }).status === 0;
const sleep = ms => new Promise(r => setTimeout(r, ms));

async function waitFor(what, seconds, check) {
  for (let i = 0; i < seconds; i++) {
    if (check()) { console.log(`${what} ready.`); return; }
    await sleep(1000);
  }
  throw new Error(`${what} did not become ready in ${seconds} seconds.`);
}

// SQL Server's own client, inside its container. -C: the certificate is its own; -b: fail on the first error;
// -I: quoted identifiers on, as the app's connections have them.
function sqlcmd(args, options = {}) {
  return spawnSync('docker', ['exec', '-e', `SQLCMDPASSWORD=${MSSQL.saPassword}`, MSSQL.container,
    '/opt/mssql-tools18/bin/sqlcmd', '-C', '-b', '-I', '-S', '127.0.0.1', '-U', 'sa', ...args], options);
}
function mariadb(sql, options = {}) {
  return spawnSync('docker', ['exec', MARIADB.container, 'mariadb', '-h', '127.0.0.1', '-u', MARIADB.user,
    `-p${MARIADB.password}`, '-e', sql], options);
}

// The procedure the convert movie turns into a PostgreSQL function.
const PROCEDURE = `create or alter procedure dbo.top_customers @count int
as
begin
    set nocount on;

    -- The customers who paid the most.
    select top (@count) c.first_name, c.last_name, sum(p.amount) as total
    from dbo.customer c
    join dbo.payment p on p.customer_id = c.customer_id
    group by c.customer_id, c.first_name, c.last_name
    order by total desc;
end`;

// What the short movies need, and what they made last time taken away again.
function movies() {
  const inMaster = sql => sqlcmd(['-d', 'master', '-Q', sql], { stdio: 'inherit' });
  const results = [
    inMaster(`if db_id('${MOVIE_DATABASE}') is null create database ${MOVIE_DATABASE};`),
    inMaster(`alter authorization on database::${MOVIE_DATABASE} to ${MSSQL.user};`),
    sqlcmd(['-d', MOVIE_DATABASE, '-Q', 'drop table if exists dbo.actor, dbo.category, dbo.city, dbo.customer;'], { stdio: 'inherit' }),
    sqlcmd(['-d', MSSQL.database, '-Q', PROCEDURE], { stdio: 'inherit' }),
    spawnSync('docker', ['exec', DB.container, 'psql', '-v', 'ON_ERROR_STOP=1', '-U', 'sample', '-d', DB.database,
      '-c', 'drop routine if exists public.top_customers;'], { stdio: 'inherit' }),
  ];
  if (results.some(r => r.status !== 0)) throw new Error('The movies\' data failed: are PostgreSQL and SQL Server running (node db.mjs up postgres mssql)?');
  console.log('The sample data is ready for the movies.');
}

// What a take changes, put back so the next one starts from the same data. The names are record.mjs's.
function reset() {
  const results = [
    sqlcmd(['-d', MSSQL.database, '-Q', 'drop table if exists dbo.new_films;'], { stdio: 'inherit' }),
    // The short movies' things too, or they would show in the tour's tree.
    sqlcmd(['-d', MSSQL.database, '-Q', 'drop procedure if exists dbo.top_customers;'], { stdio: 'inherit' }),
    sqlcmd(['-d', 'master', '-Q', `if db_id('${MOVIE_DATABASE}') is not null begin
      alter database ${MOVIE_DATABASE} set single_user with rollback immediate; drop database ${MOVIE_DATABASE}; end`], { stdio: 'inherit' }),
    mariadb(`drop table if exists demo.rental_copy;
      update sakila.customer c join sakila.customer o on o.customer_id = 2
        set c.email = 'MARY.SMITH@sakilacustomer.org', c.last_update = o.last_update where c.customer_id = 1;`, { stdio: 'inherit' }),
  ];
  if (results.some(r => r.status !== 0)) throw new Error('Reset failed: are the containers running (node db.mjs up)?');
  console.log('The sample data is as before the take.');
}

if (command === 'up') {
  // All three are started first, then waited for: they load their data side by side.
  if (!wanted('postgres')) {
    // not asked for
  } else if (exists(DB.container)) {
    run('docker', ['start', DB.container]);
  } else {
    run('docker', ['build', '-t', DB.image, path.join(REPO, 'docker', 'sample-db')]);
    run('docker', ['run', '-d', '--name', DB.container, '-p', `127.0.0.1:${DB.port}:5432`,
      '-e', 'POSTGRES_USER=sample', '-e', 'POSTGRES_PASSWORD=sample', '-e', `POSTGRES_DB=${DB.database}`,
      '-e', `DEMO_READER_PASSWORD=${DB.password}`, DB.image]);
  }
  if (!wanted('mssql')) {
    // not asked for
  } else if (exists(MSSQL.container)) {
    run('docker', ['start', MSSQL.container]);
  } else {
    // Starting it accepts SQL Server's licence; the Developer edition is free for development and tests.
    run('docker', ['build', '-t', MSSQL.image, path.join(REPO, 'docker', 'sample-db-mssql')]);
    run('docker', ['run', '-d', '--name', MSSQL.container, '--platform', 'linux/amd64', '-p', `127.0.0.1:${MSSQL.port}:1433`,
      '-e', 'ACCEPT_EULA=Y', '-e', 'MSSQL_PID=Developer', '-e', `MSSQL_SA_PASSWORD=${MSSQL.saPassword}`,
      '-e', 'MSSQL_MEMORY_LIMIT_MB=2048', MSSQL.image]);
  }
  if (!wanted('mariadb')) {
    // not asked for
  } else if (exists(MARIADB.container)) {
    run('docker', ['start', MARIADB.container]);
  } else {
    run('docker', ['build', '-t', MARIADB.image, '--build-arg', 'SERVER_IMAGE=mariadb:11.8', path.join(REPO, 'docker', 'sample-db-mysql')]);
    run('docker', ['run', '-d', '--name', MARIADB.container, '-p', `127.0.0.1:${MARIADB.port}:3306`,
      '-e', `MYSQL_ROOT_PASSWORD=${MARIADB.rootPassword}`, '-e', `MYSQL_DATABASE=${MARIADB.database}`,
      '-e', `MYSQL_USER=${MARIADB.user}`, '-e', `MYSQL_PASSWORD=${MARIADB.password}`,
      MARIADB.image, '--innodb-buffer-pool-size=64M']);
  }

  // SQL Server's image has no init scripts: the image's loader does it, here inside the server's own container. It
  // waits for the server itself, and does nothing when the data is there.
  if (wanted('mssql')) {
    run('docker', ['exec', '-e', 'SQLCMDSERVER=127.0.0.1', '-e', 'SQLCMDUSER=sa', '-e', `SQLCMDPASSWORD=${MSSQL.saPassword}`,
      MSSQL.container, '/usr/local/share/mdbnavigator/load-sample.sh']);
    console.log(`SQL Server on 127.0.0.1:${MSSQL.port} ready.`);
  }
  // Ready only once the init scripts have loaded the data: they run before the servers accept TCP connections.
  if (wanted('postgres')) {
    await waitFor(`PostgreSQL on 127.0.0.1:${DB.port}`, 120,
      () => quiet('exec', DB.container, 'pg_isready', '-h', '127.0.0.1', '-U', 'sample', '-d', DB.database));
  }
  if (wanted('mariadb')) {
    await waitFor(`MariaDB on 127.0.0.1:${MARIADB.port}`, 300, () => mariadb('desc demo.measurements', { stdio: 'ignore' }).status === 0);
  }
} else if (command === 'reset') {
  reset();
} else if (command === 'movies') {
  movies();
} else if (command === 'down') {
  for (const name of [DB.container, MSSQL.container, MARIADB.container]) {
    if (exists(name)) run('docker', ['rm', '-f', name]);
  }
} else {
  console.log('Usage: node db.mjs up [postgres] [mssql] [mariadb] | reset | movies | down');
  process.exit(1);
}

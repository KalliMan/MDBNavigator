// Makes the two sample files and checks them; the build of the image fails when a number is not the expected one.
//   node make-files.mjs <folder with the SQL files> <folder for the databases>
// With the SQLite that is built into Node: the image is the one the app's own build uses, and nothing has to be installed.
import { mkdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { crc32 } from 'node:zlib';

const [source, target] = process.argv.slice(2);
const sql = (name) => readFileSync(join(source, name), 'utf8');
mkdirSync(target, { recursive: true });

function make(name, fill, check) {
    // Foreign keys are off while loading: staff and store point to each other. Checked at the end instead.
    const db = new DatabaseSync(join(target, name), { enableForeignKeyConstraints: false });
    // One transaction, without waiting for the disk: a file from a build that was cut off is never used.
    db.exec('pragma synchronous = off; begin;');
    fill(db);
    // vacuum: no empty pages left behind. The journal mode stays "delete", SQLite's default: a file in WAL mode needs
    // files next to it, and this folder is mounted read-only.
    db.exec('commit; vacuum;');
    const all = (query) => JSON.stringify(db.prepare(query).all().map((row) => Object.values(row)));
    expect(`${name}: journal mode`, all('pragma journal_mode'), '[["delete"]]');
    expect(`${name}: integrity`, all('pragma integrity_check'), '[["ok"]]');
    expect(`${name}: broken foreign keys`, all('pragma foreign_key_check'), '[]');
    check(db);
    db.close();
}

function expect(what, actual, expected) {
    console.log(`${what}: ${actual}`);
    if (actual !== expected) {
        throw new Error(`${what}: expected ${expected}. The sample data is incomplete, or not the same.`);
    }
}

make('sakila.db', (db) => {
    db.exec(sql('10-sakila-schema.sql'));
    // Its triggers set last_update to the current time on every insert. Without them the rows keep the dates they come
    // with, and every build makes the same file. They are put back below, with the text they had.
    const triggers = db.prepare("select name, sql from sqlite_schema where type = 'trigger' order by rowid").all();
    triggers.forEach(({ name }) => db.exec(`drop trigger ${name}`));
    db.exec(sql('20-sakila-data.sql'));
    // In MySQL's Sakila a trigger on film fills this table. This port has the table, but neither the trigger nor the rows.
    db.exec('insert into film_text (film_id, title, description) select film_id, title, description from film');
    triggers.forEach((trigger) => db.exec(trigger.sql));
}, (db) => {
    // The same rows as in the MySQL and MariaDB samples.
    const expected = {
        actor: 200, address: 603, category: 16, city: 600, country: 109, customer: 599, film: 1000, film_actor: 5462,
        film_category: 1000, film_text: 1000, inventory: 4581, language: 6, payment: 16049, rental: 16044, staff: 2, store: 2,
    };
    const tables = db.prepare("select name from sqlite_schema where type = 'table' order by name").all();
    const actual = Object.fromEntries(tables.map(({ name }) => [name, db.prepare(`select count(*) as n from ${name}`).get().n]));
    expect('sakila.db: rows', JSON.stringify(actual), JSON.stringify(expected));
});

make('demo.db', (db) => db.exec(sql('90-measurements.sql')), (db) => {
    // The checksum that the CI computes on MySQL and MariaDB (crc32 of each row as text), so the million rows are the same.
    let rows = 0;
    let sum = 0;
    const read = db.prepare("select id, unixepoch(taken_at) as taken_at, sensor, value, note from measurements order by id");
    for (const row of read.iterate()) {
        rows++;
        sum += crc32([row.id, row.taken_at, row.sensor, row.value.toFixed(3), row.note].join('|'));
    }
    expect('demo.db: rows and checksum', `${rows} ${sum}`, '1000000 2147906455867439');
});

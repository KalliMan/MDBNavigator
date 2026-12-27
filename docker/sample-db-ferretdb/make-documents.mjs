// Makes Sakila's documents from its SQL files, one document per line in MongoDB's Extended JSON, and checks them; the
// build of the image fails when a number is not the expected one.
//   node make-documents.mjs <folder with the SQL files> <folder for the documents>
// Documents, not the 16 tables again: what a film or a customer consists of stands inside it, and a rental refers to both.
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { DatabaseSync } from 'node:sqlite';

const [source, target] = process.argv.slice(2);
mkdirSync(target, { recursive: true });

// Foreign keys are off while loading: staff and store point to each other.
const db = new DatabaseSync(':memory:', { enableForeignKeyConstraints: false });
db.exec(readFileSync(join(source, '10-sakila-schema.sql'), 'utf8'));
// Its triggers set last_update to the current time on every insert: every build would make other documents.
db.prepare("select name from sqlite_schema where type = 'trigger'").all().forEach(({ name }) => db.exec(`drop trigger ${name}`));
db.exec(`begin; ${readFileSync(join(source, '20-sakila-data.sql'), 'utf8')}; commit;`);

const rows = (sql) => db.prepare(sql).all();
const date = (text) => ({ $date: `${text.replace(' ', 'T')}Z` });
const money = (number) => ({ $numberDecimal: number.toFixed(2) });
// Without the fields that have no value: a document simply doesn't have them.
const filled = (fields) => Object.fromEntries(Object.entries(fields).filter(([, value]) => value !== null && String(value).trim() !== ''));

function groupBy(list, key, value) {
    const groups = new Map();
    for (const row of list) {
        groups.set(row[key], [...(groups.get(row[key]) ?? []), value(row)]);
    }
    return (id) => groups.get(id) ?? [];
}

const addresses = new Map(rows(`
    select a.address_id, a.address, a.address2, a.district, a.postal_code, a.phone, c.city, n.country
    from address a join city c on c.city_id = a.city_id join country n on n.country_id = c.country_id`)
    .map((a) => [a.address_id, filled({ street: a.address, street2: a.address2, district: a.district, postalCode: a.postal_code,
        city: a.city, country: a.country, phone: a.phone })]));
const actors = groupBy(rows('select fa.film_id, a.* from film_actor fa join actor a on a.actor_id = fa.actor_id order by fa.film_id, a.actor_id'),
    'film_id', (a) => ({ actorId: a.actor_id, firstName: a.first_name, lastName: a.last_name }));
const categories = groupBy(rows('select fc.film_id, c.name from film_category fc join category c on c.category_id = fc.category_id order by 1, 2'),
    'film_id', (c) => c.name);
const staff = groupBy(rows('select * from staff order by staff_id'), 'store_id',
    (s) => ({ staffId: s.staff_id, firstName: s.first_name, lastName: s.last_name, email: s.email, active: Number(s.active) === 1 }));
// Five payments belong to no rental, so they are in no document.
const payments = groupBy(rows('select * from payment where rental_id is not null order by payment_id'), 'rental_id',
    (p) => ({ amount: money(p.amount), paidAt: date(p.payment_date), staffId: p.staff_id }));

const collections = {
    films: rows('select f.*, l.name as language from film f join language l on l.language_id = f.language_id order by f.film_id').map((f) => ({
        _id: f.film_id, title: f.title, description: f.description, releaseYear: Number(f.release_year), language: f.language.trim(),
        rating: f.rating, length: f.length, rentalDays: f.rental_duration, rentalRate: money(f.rental_rate),
        replacementCost: money(f.replacement_cost), specialFeatures: (f.special_features ?? '').split(',').filter(Boolean),
        categories: categories(f.film_id), actors: actors(f.film_id), updatedAt: date(f.last_update) })),
    customers: rows('select * from customer order by customer_id').map((c) => ({
        _id: c.customer_id, firstName: c.first_name, lastName: c.last_name, email: c.email, active: Number(c.active) === 1,
        storeId: c.store_id, address: addresses.get(c.address_id), createdAt: date(c.create_date) })),
    rentals: rows('select r.*, i.film_id, i.store_id from rental r join inventory i on i.inventory_id = r.inventory_id order by r.rental_id').map((r) => ({
        _id: r.rental_id, filmId: r.film_id, customerId: r.customer_id, storeId: r.store_id, staffId: r.staff_id, rentedAt: date(r.rental_date),
        // null, not left out: the film is still with the customer.
        returnedAt: r.return_date === null ? null : date(r.return_date), payments: payments(r.rental_id) })),
    stores: rows('select * from store order by store_id').map((s) => ({
        _id: s.store_id, managerId: s.manager_staff_id, address: addresses.get(s.address_id), staff: staff(s.store_id) })),
};

const sum = (list, count) => list.reduce((total, document) => total + count(document), 0);
const actual = {
    ...Object.fromEntries(Object.entries(collections).map(([name, documents]) => [name, documents.length])),
    actorsInFilms: sum(collections.films, (f) => f.actors.length), categoriesInFilms: sum(collections.films, (f) => f.categories.length),
    paymentsInRentals: sum(collections.rentals, (r) => r.payments.length), staffInStores: sum(collections.stores, (s) => s.staff.length),
    customersWithCity: sum(collections.customers, (c) => (c.address?.city ? 1 : 0)),
};
const expected = {
    films: 1000, customers: 599, rentals: 16044, stores: 2,
    actorsInFilms: 5462, categoriesInFilms: 1000, paymentsInRentals: 16044, staffInStores: 2, customersWithCity: 599,
};
console.log(JSON.stringify(actual));
if (JSON.stringify(actual) !== JSON.stringify(expected)) {
    throw new Error(`Expected ${JSON.stringify(expected)}. The sample data is incomplete, or not the same.`);
}
for (const [name, documents] of Object.entries(collections)) {
    writeFileSync(join(target, `${name}.json`), documents.map((document) => `${JSON.stringify(document)}\n`).join(''));
}

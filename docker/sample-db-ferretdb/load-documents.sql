-- Sakila's documents (make-documents.mjs), into the database sakila. The functions are DocumentDB's: the ones FerretDB calls for
-- insertMany and createIndex. create_indexes_non_concurrently is an internal one; the public one only puts an index on a
-- waiting list. The image's version is fixed, so they can't change under us.

create temp table lines (number bigint generated always as identity, document text);

create function pg_temp.load(collection text, indexes text) returns void language plpgsql as $$
declare
    batch bigint;
    answer record;
begin
    for batch in select distinct number / 5000 from lines order by 1 loop
        -- In "from": as (insert(...)).* PostgreSQL would call it once for each column of its answer.
        select * into answer from documentdb_api.insert('sakila', (
            select format('{"insert": %s, "documents": [%s]}', to_json(collection), string_agg(document, ',' order by number))::documentdb_core.bson
            from lines where number / 5000 = batch));
        if not answer.p_success then
            raise exception 'Loading % failed: %', collection, answer.p_result;
        end if;
    end loop;
    if indexes is not null then
        perform documentdb_api_internal.create_indexes_non_concurrently('sakila',
            format('{"createIndexes": %s, "indexes": %s}', to_json(collection), indexes)::documentdb_core.bson, true);
    end if;
    truncate lines;
end $$;

-- One document per line, taken as it is: as "csv" with a quote and a delimiter that are in none of them.
\set films :folder '/films.json'
copy lines (document) from :'films' with (format csv, quote e'\x01', delimiter e'\x02');
select pg_temp.load('films', '[
    {"key": {"title": 1}, "name": "title_1", "unique": true},
    {"key": {"rating": 1, "length": -1}, "name": "rating_1_length_-1"},
    {"key": {"actors.lastName": 1}, "name": "actors.lastName_1"}]');

\set customers :folder '/customers.json'
copy lines (document) from :'customers' with (format csv, quote e'\x01', delimiter e'\x02');
select pg_temp.load('customers', '[
    {"key": {"email": 1}, "name": "email_1", "unique": true},
    {"key": {"lastName": 1, "firstName": 1}, "name": "lastName_1_firstName_1"}]');

\set rentals :folder '/rentals.json'
copy lines (document) from :'rentals' with (format csv, quote e'\x01', delimiter e'\x02');
select pg_temp.load('rentals', '[
    {"key": {"customerId": 1, "rentedAt": -1}, "name": "customerId_1_rentedAt_-1"},
    {"key": {"filmId": 1}, "name": "filmId_1"}]');

\set stores :folder '/stores.json'
copy lines (document) from :'stores' with (format csv, quote e'\x01', delimiter e'\x02');
select pg_temp.load('stores', null);

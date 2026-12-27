-- One large collection, so there is a command that streams for a while and can be stopped: db.measurements.find()
-- A million documents with a number, a time, a decimal and a text, generated rather than downloaded. The same values as
-- docker/sample-db/90-measurements.sql makes for PostgreSQL. In the database demo.

-- The collection gets its real name at the very end: the health check looks for that name, so a load that was cut off never
-- counts as done.
create function pg_temp.generate(first integer, last integer) returns void language plpgsql as $$
declare
    answer record;
begin
    select * into answer from documentdb_api.insert('demo', (
        select format('{"insert": "measurements_loading", "documents": [%s]}', string_agg(format(
                '{"_id": %s, "takenAt": {"$date": {"$numberLong": "%s"}}, "sensor": %s, "value": %s, "note": "reading %s"}',
                g,
                (extract(epoch from timestamptz '2026-01-01 00:00:00+00' + g * interval '30 seconds') * 1000)::bigint,
                1 + g % 50,
                round((20 + 10 * sin(g / 1000.0) + (g % 7) * 0.25)::numeric, 3),
                g), ',' order by g))::documentdb_core.bson
        from generate_series(first, last) as g));
    if not answer.p_success then
        raise exception 'Generating the measurements failed: %', answer.p_result;
    end if;
end $$;

-- A statement of its own for every 5,000 (\gexec runs each row as one): in one loop PostgreSQL keeps the memory of all of them
-- until the end, more than the public demo's container has.
select format('select pg_temp.generate(%s, %s)', first, first + 4999) from generate_series(1, 1000000, 5000) as first \gexec

select documentdb_api_internal.create_indexes_non_concurrently('demo', '{"createIndexes": "measurements_loading",
    "indexes": [{"key": {"sensor": 1, "takenAt": 1}, "name": "sensor_1_takenAt_1"}]}', true);

vacuum analyze;

select documentdb_api.rename_collection('demo', 'measurements_loading', 'measurements');

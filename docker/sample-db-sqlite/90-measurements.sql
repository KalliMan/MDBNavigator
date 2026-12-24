-- One large table, so there is a query that streams for a while and can be stopped:
--   select * from measurements;
-- A million rows with a number, a time, a decimal and a text, generated rather than downloaded. The same rows as
-- docker/sample-db/90-measurements.sql makes for PostgreSQL, with the types a SQLite user would write.
create table measurements (
    id       integer primary key,
    taken_at datetime,
    sensor   integer,
    value    decimal(9, 3),
    note     varchar(20)
);

-- SQLite has no date type: a time is a text in the form its own date functions read and write, in UTC.
insert into measurements (id, taken_at, sensor, value, note)
with recursive numbers (g) as (
    select 1
    union all
    select g + 1 from numbers where g < 1000000
)
select g,
       datetime(unixepoch('2026-01-01 00:00:00') + 30 * g, 'unixepoch'),
       1 + g % 50,
       round(20 + 10 * sin(g / 1000.0) + (g % 7) * 0.25, 3),
       'reading ' || g
from numbers;

create index measurements_sensor_taken_at on measurements (sensor, taken_at);

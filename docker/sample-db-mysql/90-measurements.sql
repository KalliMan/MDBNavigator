-- One large table, so there is a query that streams for a while and can be stopped:
--   select * from demo.measurements;
-- A million rows with a number, a time, a decimal and a text, generated rather than downloaded. The same rows as
-- docker/sample-db/90-measurements.sql makes for PostgreSQL, in MySQL's nearest types. For MySQL and MariaDB.
-- Runs in the database demo, as the user sample (load-sample.sh).

-- A timestamp is read in the session's time zone.
set time_zone = '+00:00';

-- The table gets its real name at the very end: the services' health check looks for that name, so a load that was
-- cut off never counts as done.
create table measurements_loading (
    id       int           not null,
    taken_at timestamp     null,
    sensor   int           null,
    value    decimal(9, 3) null,
    note     varchar(20)   null,
    primary key (id)
) comment 'A million generated rows, to show streaming and Stop.';

-- Six digits make the numbers from 1 to 1,000,000: the two servers have no common generate_series. In the order of the
-- key: twice as fast, and the table takes less than half the space.
insert into measurements_loading (id, taken_at, sensor, value, note)
with digits as (
    select 0 as d union all select 1 union all select 2 union all select 3 union all select 4
    union all select 5 union all select 6 union all select 7 union all select 8 union all select 9
)
select g,
       timestamp '2026-01-01 00:00:00' + interval 30 * g second,
       1 + g % 50,
       round(20 + 10 * sin(g / 1000.0) + (g % 7) * 0.25, 3),
       concat('reading ', g)
from (
    select 1 + a.d + 10 * b.d + 100 * c.d + 1000 * d.d + 10000 * e.d + 100000 * f.d as g
    from digits as a, digits as b, digits as c, digits as d, digits as e, digits as f
) as numbers
order by g;

create index measurements_sensor_taken_at on measurements_loading (sensor, taken_at);

analyze table measurements_loading;

rename table measurements_loading to measurements;

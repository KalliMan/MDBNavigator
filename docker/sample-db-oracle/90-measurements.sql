-- One large table, so there is a query that streams for a while and can be stopped:
--   select * from demo.measurements;
-- A million rows with a number, a time, a decimal and a text, generated rather than downloaded. The same rows as
-- docker/sample-db/90-measurements.sql makes for PostgreSQL, in Oracle's nearest types.
-- Runs as SYS in the database FREEPDB1 (load-sample.sh): an ordinary user can't make another one.

-- A schema is a user in Oracle. This one only owns the table: it has no password, so nobody can sign in as it.
create user demo no authentication default tablespace users quota unlimited on users;
alter session set current_schema = demo;

-- The table gets its real name at the very end: the service's health check looks for that name, so a load that was
-- cut off never counts as done.
-- taken_at is a moment, shown in the session's time zone, like PostgreSQL's timestamptz. Not "with time zone": Oracle
-- would index such a column through a hidden second one.
create table measurements_loading (
    id       number(10)                        not null,
    taken_at timestamp(0) with local time zone,
    sensor   number(10),
    value    number(9, 3),
    note     varchar2(20),
    constraint measurements_pk primary key (id)
);

comment on table measurements_loading is 'A million generated rows, to show streaming and Stop.';

-- append writes the rows straight into the table's file, not through the redo log as well.
insert /*+ append */ into measurements_loading (id, taken_at, sensor, value, note)
select g,
       timestamp '2026-01-01 00:00:00 +00:00' + numtodsinterval(30 * g, 'second'),
       1 + mod(g, 50),
       round(20 + 10 * sin(g / 1000) + mod(g, 7) * 0.25, 3),
       'reading ' || g
from (select level as g from dual connect by level <= 1000000);

commit;

create index measurements_sensor_taken_at on measurements_loading (sensor, taken_at);

exec dbms_stats.gather_schema_stats('DEMO')

grant select, insert, update, delete on measurements_loading to sakila;

alter table measurements_loading rename to measurements;

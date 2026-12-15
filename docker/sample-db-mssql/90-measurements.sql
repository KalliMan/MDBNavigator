-- One large table, so there is a query that streams for a while and can be stopped:
--   select * from demo.measurements;
-- A million rows with a number, a time, a decimal and a text, generated rather than downloaded. The same rows as
-- docker/sample-db/90-measurements.sql makes for PostgreSQL, in SQL Server's nearest types.
-- Runs in the database sakila (load-sample.sh).
create schema demo;
go

create table demo.measurements (
    id       int               not null,
    taken_at datetimeoffset(0) null,
    sensor   int               null,
    value    decimal(9, 3)     null,
    note     varchar(20)       null,
    constraint PK_measurements primary key (id)
);

-- TABLOCK: one lock for the whole insert, and the rows are logged in bulk (the database uses the simple recovery
-- model, see load-sample.sh).
insert into demo.measurements with (tablock) (id, taken_at, sensor, value, note)
select g.value,
       dateadd(second, 30 * g.value, cast('2026-01-01 00:00:00 +00:00' as datetimeoffset(0))),
       1 + g.value % 50,
       round(20 + 10 * sin(g.value / 1000.0) + (g.value % 7) * 0.25, 3),
       concat('reading ', g.value)
from generate_series(1, 1000000) as g;

create index measurements_sensor_taken_at on demo.measurements (sensor, taken_at);

exec sys.sp_addextendedproperty
    @name = N'MS_Description', @value = N'A million generated rows, to show streaming and Stop.',
    @level0type = N'SCHEMA', @level0name = N'demo',
    @level1type = N'TABLE', @level1name = N'measurements';

update statistics demo.measurements;
go

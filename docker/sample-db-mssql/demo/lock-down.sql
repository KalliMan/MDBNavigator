-- The public demo's SQL Server (compose.demo.yaml; docs/security.md, "Public demo"): the read-only user demo_reader
-- for guests, and what keeps one guest out of the next one's way. load-sample.sh runs it once, as sa, in master, after
-- the data. $(DEMO_READER_PASSWORD) comes from the environment.

-- demo_reader is a user of sakila only (a contained user), not a login of the server. A login may change its own
-- default language and database, also without any permission, and guests share this one: a guest who did would give
-- all others errors in another language. (A DDL trigger doesn't help: SQL Server keeps the new language in memory even
-- when the trigger rolls the change back.) A user can't be changed in a read-only database, and sakila is one at
-- the end. A contained user also can't connect to another database.
exec sys.sp_configure 'show advanced options', 1;
reconfigure;
-- One CPU per query. Express has no Resource Governor, and the container has one CPU anyway: parallel plans would only
-- take more memory and threads.
exec sys.sp_configure 'max degree of parallelism', 1;
-- For users with a password of their own, below.
exec sys.sp_configure 'contained database authentication', 1;
reconfigure;
go

-- Temporary tables and big sorts go to tempdb. Capped, or one query could fill the server's disk: 1 GB for all data
-- files together, 512 MB for the log. A query that needs more fails, and the space is free again when it ends.
declare @files int = (select count(*) from tempdb.sys.database_files where type = 0);
declare @sql nvarchar(max) = (
    select string_agg(cast(concat(N'alter database tempdb modify file (name = ', quotename(name), N', filegrowth = 64MB, maxsize = ',
        iif(type = 0, 1024 / @files, 512), N'MB);') as nvarchar(max)), N' ')
    from tempdb.sys.database_files);
exec (@sql);
go

-- What guests run, to look back at what someone tried (the demo terms say it is logged): files of 10 MB in
-- /var/opt/mssql/log, the last 5 kept. Not the health check, which is sqlcmd.
-- IF: a load that was cut off starts over, and the event session and the login are the server's, not sakila's.
if exists (select 1 from sys.server_event_sessions where name = N'demo_statements')
    drop event session demo_statements on server;
create event session demo_statements on server
    add event sqlserver.sql_batch_starting (action (sqlserver.session_id, sqlserver.database_name) where sqlserver.client_app_name = N'MDBNavigator'),
    add event sqlserver.rpc_starting (action (sqlserver.session_id, sqlserver.database_name) where sqlserver.client_app_name = N'MDBNavigator')
    add target package0.event_file (set filename = N'/var/opt/mssql/log/demo_statements.xel', max_file_size = 10, max_rollover_files = 5)
    with (startup_state = on);
alter event session demo_statements on server state = start;
go

-- Errors that any query can run into (tempdb full, not enough memory, a query too complex) also go to SQL Server's error
-- log by default, which has no size limit on Linux: a guest's loop of such errors would write to the disk all the time.
-- The guest still gets them. 1101, 1105, 9002: no space. 701, 802, 8645, 1204: no memory. 8623: no plan.
declare @messages nvarchar(max) = (
    select string_agg(concat(N'exec sys.sp_altermessage ', message_id, N', ''WITH_LOG'', ''false'';'), N' ')
    from sys.messages
    where language_id = 1033 and is_event_logged = 1 and message_id in (701, 802, 1101, 1105, 1204, 8623, 8645, 9002));
exec (@messages);
go

-- AUTO_CLOSE, which Express switches on, would close and reopen the database between two visitors.
alter database sakila set auto_close off;
alter database sakila set containment = partial;
if suser_id(N'demo_reader') is not null
    drop login demo_reader;
-- A login first, for CHECK_POLICY = OFF: the password is random hex (docs/hosting.md), which SQL Server's policy for
-- passwords refuses, and for a user the policy can't be switched off. The login then becomes the contained user.
create login demo_reader with password = N'$(DEMO_READER_PASSWORD)', check_policy = off;
go
use sakila;
-- Reading, the definitions for the tree's scripts, and query plans. No VIEW DATABASE STATE: it would show each guest
-- the others' queries.
create user demo_reader for login demo_reader;
exec sys.sp_migrate_user_to_contained @username = N'demo_reader', @rename = N'copy_login_name', @disablelogin = N'disable_login';
drop login demo_reader;
grant select, view definition, showplan to demo_reader;
exec sys.sp_addextendedproperty @name = N'MDBNavigator sample',
    @value = N'Sakila and demo.measurements, loaded by sample-db-mssql-load';
go
use master;
-- Nothing can be written, whatever the permissions say, and no query takes locks, so a guest can't block the others
-- (SELECT is enough for WITH (TABLOCKX)).
alter database sakila set read_only with rollback immediate;
go
alter login sa disable;
go

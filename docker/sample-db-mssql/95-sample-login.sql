-- The login people connect with: sample, password sample, as on the PostgreSQL side. It owns the database sakila
-- (so it is dbo there and may do anything in it) and opens it by default, but has no rights on the server itself;
-- sa is for that. Runs in master (load-sample.sh), after the data.
-- CHECK_POLICY = OFF: SQL Server would refuse a password this short. It is a sample on this machine only (the port
-- is published to 127.0.0.1); set your own with ALTER LOGIN before opening it to anyone else.
-- IF: the login survives a reload of sakila (load-sample.sh drops a half-loaded database and starts again).
if suser_id(N'sample') is null
    create login sample with password = N'sample', default_database = sakila, check_policy = off;
go

alter authorization on database::sakila to sample;
go

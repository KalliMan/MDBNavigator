-- The last step of the load for the public demo (load-sample.sh): the user the guests share, and nobody else.
-- FerretDB lets every user it knows write, whatever roles they have: it runs all commands as the one PostgreSQL user that it
-- connects with itself. So in the demo that one is demo_reader too (compose.demo.yaml), who can't write.

create role demo_reader login password :'password' connection limit 40;
-- Only reading: DocumentDB's own role for it, which lacks these two.
grant documentdb_readonly_role to demo_reader;
grant usage on schema documentdb_core, documentdb_api, documentdb_api_catalog, documentdb_api_internal, documentdb_data to demo_reader;
grant select on all tables in schema documentdb_data to demo_reader;
-- A second refusal, and the only one for updateUser: PostgreSQL lets every user change their own password, and one guest could
-- lock out all others. No command of FerretDB's can switch it off.
alter role demo_reader set default_transaction_read_only = on;
-- Stop doesn't reach the server: a stopped command goes on until this ends it. FerretDB would let a command's own
-- maxTimeMS lift it; the second setting, which only a superuser can change, is the most it can ask for.
alter role demo_reader set statement_timeout = '30s';
alter role demo_reader set documentdb.maxCustomCommandTimeoutLimit = 30000;
-- Disk for the sorts of one connection, and one CPU core per command.
alter role demo_reader set temp_file_limit = '256MB';
alter role demo_reader set max_parallel_workers_per_gather = 0;

-- Every command, to look back at what someone tried (docs/hosting.md says how to read it).
alter role demo_reader set log_statement = 'all';
alter role demo_reader set log_parameter_max_length = '16kB';

-- DocumentDB's own jobs (building waiting indexes every two seconds, deleting expired documents): nothing here needs them.
select cron.unschedule(jobid) from cron.job;

-- The superuser that made the data. Without a password nobody can sign in with it over the network.
select format('alter role %I password null', current_user) \gexec

-- The last step of the load for the public demo (load-sample.sh): the user the guests share, and nobody else.
-- Writing is refused twice: demo_reader has no right to, and the server runs with --read-only (compose.demo.yaml).
-- Read-only also stops SET PASSWORD, which MariaDB otherwise allows everyone for their own account: one guest could
-- lock out all others.

-- max_statement_time: 30 seconds, as on PostgreSQL. A guest can SET it to 0; then the app's MaxRunSeconds stops the run.
create user 'demo_reader'@'%' identified by '@DEMO_READER_PASSWORD@' with max_user_connections 20 max_statement_time 30;
grant select, show view, execute, show create routine on sakila.* to 'demo_reader'@'%';
grant select, show view on demo.* to 'demo_reader'@'%';

-- The two accounts that can write. sample stays, locked: Sakila's views and routines run with its rights.
alter user 'sample'@'%' account lock;
-- Last: this is the account the script runs as.
alter user root@localhost account lock;

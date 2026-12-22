#!/bin/bash
# Loads the sample data: Sakila into the database sakila, and the big table into the database demo. For MySQL and
# MariaDB. Their images run it once, at the first start, when the data volume is empty.
# Not executable on purpose: the image's entrypoint then reads it into its own shell (which stops at the first error)
# instead of starting it. So docker_process_sql is there, which runs the server's own client (mysql or mariadb) as root
# against the temporary server, and mysql_note, which writes to the log.
# The user sample and the empty database sakila are there already: the entrypoint made them from the MYSQL_* variables.

sample=/usr/local/share/mdbnavigator/sample

# Everything is created by the user sample, not by root. The creator of a view, procedure, function or trigger is its
# DEFINER, and only that user (or an administrator) may read a procedure's text and stop it while it runs.
# The client warns about a password on the command line; this one is no secret.
as_sample() {
    docker_process_sql --user="$MYSQL_USER" --password="$MYSQL_PASSWORD" --default-character-set=utf8mb4 "$@"
}

# The public demo (compose.demo.yaml) sets DEMO_READER_PASSWORD: the data is then locked down after the load.
if [ -n "${DEMO_READER_PASSWORD:-}" ]; then
    # It goes into a SQL text below, so only characters that mean nothing there (hex and base64 fit).
    case "$DEMO_READER_PASSWORD" in
        *[!A-Za-z0-9+/=._-]*) mysql_error "DEMO_READER_PASSWORD may contain only letters, digits and + / = . _ -" ;;
    esac
    # The demo's server runs with --read-only, this temporary one too. Only this one is opened: the real one starts anew.
    docker_process_sql <<< "set global read_only = 0;"
fi

mysql_note "Loading Sakila..."
# Drops the database sakila and creates it again. sample's rights on it stay.
as_sample < "$sample/10-sakila-schema.sql"
# 46,000 inserts, each of which would wait for the disk with autocommit on (a minute on MariaDB, four on MySQL). The
# file ends with ALTER TABLE, which commits them.
as_sample --init-command="set autocommit = 0" < "$sample/20-sakila-data.sql"

mysql_note "Generating demo.measurements (a million rows)..."
# Only root may make another database.
docker_process_sql <<< "create database demo; grant all on demo.* to '$MYSQL_USER'@'%';"
as_sample --database=demo < "$sample/90-measurements.sql" > /dev/null

mysql_note "The sample data is loaded: databases sakila and demo, user $MYSQL_USER."

if [ -n "${DEMO_READER_PASSWORD:-}" ]; then
    lock_down=$(< "$sample/demo-lock-down.sql")
    docker_process_sql <<< "${lock_down//@DEMO_READER_PASSWORD@/$DEMO_READER_PASSWORD}"
    mysql_note "Locked down for the public demo: only demo_reader can sign in."
fi

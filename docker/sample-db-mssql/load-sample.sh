#!/bin/bash
# Loads the sample data into sample-db-mssql, once. docker-compose.yml runs it in the one-shot service
# sample-db-mssql-load, from the same image; sqlcmd finds the server, user and password in SQLCMDSERVER, SQLCMDUSER
# and SQLCMDPASSWORD.
# Runs at every `docker compose --profile mssql up`, so it first looks whether the data is there: the volume keeps it.
# The marker, a property of the database sakila, is written last, so a load that was cut off is started again from
# the beginning. sample-db-mssql's health check looks for the same marker.
set -euo pipefail

scripts=/usr/local/share/mdbnavigator/sample
marker="MDBNavigator sample"

# -C: the server's certificate is its own, self-signed. -b: stop with an error code at the first error. -r1: error
# messages to stderr, so they still show when the output is thrown away. -I: quoted identifiers on, as SSMS and
# SqlClient set it.
sql() {
    /opt/mssql-tools18/bin/sqlcmd -C -b -r1 -I "$@"
}

# Is the data there? Asked until SQL Server answers: it takes a while before it accepts logins (the first time longer,
# while it sets up its system databases), and after a restart it accepts them before sakila is open again (error
# 904, "cannot be autostarted during server startup").
state_query="set nocount on;
    if db_id(N'sakila') is null select 'none'
    else select case when exists (select 1 from sakila.sys.extended_properties where class = 0 and name = N'$marker')
                     then 'loaded' else 'partial' end"
# The public demo (compose.demo.yaml sets DEMO_READER_PASSWORD): when the load is complete, sa is switched off and
# demo_reader can log in (demo/lock-down.sql, its last batch). So demo_reader is asked first; while sa still works, the
# load isn't finished, and whatever sakila is there is half-done.
demo=${DEMO_READER_PASSWORD:+yes}
ask() {
    if [ -n "$demo" ] && SQLCMDPASSWORD=$DEMO_READER_PASSWORD sql -U demo_reader -d sakila -l 5 -h -1 -W -Q "$state_query" 2> /dev/null; then
        return
    fi
    sql -l 5 -h -1 -W -Q "$state_query" 2> "$last_error" | sed "${demo:+s/loaded/partial/}"
}
# The last attempt's error is kept: a wrong sa password (the volume keeps the one of the first start) must say so.
last_error=$(mktemp)
# The wait is limited by time, not by a number of tries: with the server's container down, each try takes the whole
# login timeout, so a count would run for many minutes (a sa password too weak for SQL Server's policy makes it exit
# and restart in a loop). 300 seconds from the start of the script (SECONDS) leave room for the first start on a slow or
# emulated machine. The limit is only for waiting for the server, never for the load below.
until loaded=$(ask); do
    if [ "$SECONDS" -ge 300 ]; then
        echo "SQL Server at $SQLCMDSERVER did not answer in time, or refused the login. Its last answer:" >&2
        cat "$last_error" >&2
        echo "The log of sample-db-mssql may say why." >&2
        exit 1
    fi
    sleep 2
done
rm -f "$last_error"

case "$loaded" in
    loaded)
        echo "The sample data is already loaded."
        exit 0
        ;;
    partial)
        echo "Found a half-loaded sakila (an earlier load was cut off); dropping it and loading again."
        sql -Q "alter database sakila set single_user with rollback immediate; drop database sakila;"
        ;;
esac

echo "Loading Sakila (about a minute)..."
# Sakila's schema script creates the database itself.
sql -i "$scripts/10-sakila-schema.sql"
# A sample needs no log backups: simple recovery keeps the log small and lets the big insert be logged in bulk.
# Delayed durability while loading: each of the 46,000 inserts commits on its own, and without it each one waits for
# the log to reach the disk. Switched off again before the marker, whose commit then writes everything before it.
sql -Q "alter database sakila set recovery simple; alter database sakila set delayed_durability = forced;"
# Their "(1 rows affected)" lines are thrown away.
sql -d sakila -i "$scripts/20-sakila-data.sql" > /dev/null
echo "Generating demo.measurements (a million rows)..."
sql -d sakila -i "$scripts/90-measurements.sql"
if [ -n "$demo" ]; then
    # Not the login sample: its password is public and it may write.
    sql -Q "alter database sakila set delayed_durability = disabled;"
    sql -i /usr/local/share/mdbnavigator/demo-lock-down.sql
    echo "The sample data is loaded and locked down: database sakila, read-only user demo_reader, sa switched off."
    exit 0
fi
sql -i "$scripts/95-sample-login.sql"
sql -Q "alter database sakila set delayed_durability = disabled;"
sql -d sakila -Q "exec sys.sp_addextendedproperty @name = N'$marker',
    @value = N'Sakila and demo.measurements, loaded by sample-db-mssql-load';"
echo "The sample data is loaded: database sakila, login sample (password sample)."

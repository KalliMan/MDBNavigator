#!/bin/bash
# Loads the sample data: Sakila into the schema SAKILA, and the big table into the schema DEMO. The image runs it once, at
# the first start, when the data volume is empty. The user SAKILA is there already: the image's entrypoint made it from
# APP_USER and APP_USER_PASSWORD.
# When a statement fails, this ends with an error, and the container with it. Compose then starts it again, without the
# load, and it stays unhealthy.
set -euo pipefail

sample=/opt/oracle/mdbnavigator/sample

# SQL*Plus goes on after an error unless it is told not to. "define off": an & in a script is only a character.
strict="whenever sqlerror exit failure rollback
whenever oserror exit failure rollback
set define off feedback off"

# Everything of Sakila is created by SAKILA itself: its scripts ask for "my" objects (user_types), which for SYS would be
# Oracle's own.
as_sakila() {
    { echo "$strict"; cat; } | sqlplus -s -L "$APP_USER/$APP_USER_PASSWORD@//127.0.0.1/FREEPDB1"
}

as_sys() {
    { echo "$strict"; echo "alter session set container = FREEPDB1;"; cat; } | sqlplus -s / as sysdba
}

echo "Loading Sakila..."
# The port has a "/" after most of its statements. SQL*Plus takes it as "run that again", and the second CREATE INDEX
# fails. It belongs only after a trigger, whose last line is END;.
awk '/^\/[ \t]*$/ && last !~ /^END;/ { next } NF { last = $0 } { print }' "$sample/10-sakila-schema.sql" | as_sakila
as_sakila < "$sample/20-sakila-packages.sql"
# Its triggers write the current time into last_update and create_date. Off for the load, the rows keep their own dates;
# 40-after-sakila.sql switches them on again.
as_sakila <<'SQL'
begin
    for t in (select trigger_name from user_triggers) loop
        execute immediate 'alter trigger ' || t.trigger_name || ' disable';
    end loop;
end;
/
SQL
as_sakila < "$sample/30-sakila-data.sql"
as_sakila < "$sample/40-after-sakila.sql"

echo "Generating DEMO.MEASUREMENTS (a million rows)..."
as_sys < "$sample/90-measurements.sql"

echo "The sample data is loaded: schemas SAKILA and DEMO, user $APP_USER."

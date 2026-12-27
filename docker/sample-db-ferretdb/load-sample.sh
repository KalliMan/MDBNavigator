#!/bin/bash
# Loads the sample data. PostgreSQL's image runs it once, at the first start, when the data volume is empty. Not executable on
# purpose: the entrypoint then reads it into its own shell, which stops at the first error and has docker_process_sql.

sample=/usr/local/share/mdbnavigator/sample

# The public demo (compose.demo.yaml) sets DEMO_READER_PASSWORD: the data is then locked down after the load. The same rule
# as for the MariaDB sample, which gets the same password. Checked first, not after the work.
if [ -n "${DEMO_READER_PASSWORD:-}" ]; then
    case "$DEMO_READER_PASSWORD" in
        *[!A-Za-z0-9+/=._-]*) echo >&2 "DEMO_READER_PASSWORD may contain only letters, digits and + / = . _ -"; exit 1 ;;
    esac
fi

echo "Loading Sakila..."
docker_process_sql -q -o /dev/null -v folder="$sample" -f "$sample/load-documents.sql"
echo "Generating demo.measurements (a million documents)..."
docker_process_sql -q -o /dev/null -f "$sample/90-measurements.sql"

if [ -n "${DEMO_READER_PASSWORD:-}" ]; then
    docker_process_sql -q -v password="$DEMO_READER_PASSWORD" -f "$sample/demo-lock-down.sql"
    echo "Locked down for the public demo: only demo_reader can sign in, and may only read."
fi
echo "The sample data is loaded: databases sakila and demo."

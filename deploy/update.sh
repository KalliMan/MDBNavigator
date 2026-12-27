#!/bin/sh
# Rebuilds the public demo on its server with fresh base images and restarts what changed (docs/hosting.md).
#   sh deploy/update.sh
# The weekly timer (mdbnavigator-update.timer) runs it too. It never pulls code: new code goes live only when the
# owner runs git pull first.
set -eu
cd "$(dirname "$0")/.."

compose() {
    docker compose -f docker-compose.yml -f compose.demo.yaml "$@"
}

# MS SQL Server runs only with mssql in COMPOSE_PROFILES in .env. Compose leaves it running when that is taken out again.
if compose config --services | grep -qx sample-db-mssql; then
    sql_server=yes
    # It holds 1 to 2 GB of memory and gives none back, and the UI's build may need up to 4 GB: too much for a 4 GB
    # server. So it rests while the images are built, and starts again whatever happens: a failed build must leave
    # the demo as it was.
    compose stop sample-db-mssql
    trap 'compose start sample-db-mssql' EXIT
    trap 'exit 1' HUP INT TERM
else
    sql_server=
    compose rm -fs sample-db-mssql sample-db-mssql-load
fi

# The same for MariaDB (mariadb in COMPOSE_PROFILES). It is small, so it keeps running during the build.
if compose config --services | grep -qx sample-db-mariadb; then
    maria_db=yes
else
    maria_db=
    compose rm -fs sample-db-mariadb
fi

# And for FerretDB (ferretdb in COMPOSE_PROFILES), which is two services.
if compose config --services | grep -qx sample-db-ferretdb; then
    ferret_db=yes
else
    ferret_db=
    compose rm -fs sample-db-ferretdb sample-db-ferretdb-postgres
fi

# Caddy is a ready-made image. The app and the sample databases are built here on fresh base images (.NET, Node,
# PostgreSQL 17, SQL Server 2022, MariaDB 11.8), so their security fixes arrive without a code change. Not FerretDB and
# DocumentDB: their versions are fixed and belong together, so new ones come with a change of the code.
compose pull --ignore-buildable
compose build --pull
# The PostgreSQL under FerretDB is built on that fixed image, and gets PostgreSQL's minor releases and Debian's fixes
# from a step that updates its packages (docker/sample-db-ferretdb/Dockerfile). With the same image below it, the build
# cache would hand back that step's first result for ever, also after the prune at the end. So this one is built in full.
if [ -n "$ferret_db" ]; then
    compose build --no-cache sample-db-ferretdb-postgres
fi
# Recreates only the containers whose image or settings changed. Data stays in the volumes.
compose up -d --remove-orphans
# Old images and build cache would fill the disk over the weeks.
docker image prune -f
docker builder prune -f

if [ -n "$sql_server" ]; then
    trap - EXIT
fi
# A new SQL Server image updates its system databases at its first start, and an empty volume is loaded first, MariaDB's
# and FerretDB's too: minutes on this server. If one never gets ready, guests get the other samples and nothing else would show it, so
# fail here: the owner gets the email.
if [ -n "$sql_server$maria_db$ferret_db" ]; then
    compose up -d --wait --wait-timeout 900 ${sql_server:+sample-db-mssql} ${maria_db:+sample-db-mariadb} \
        ${ferret_db:+sample-db-ferretdb}
fi

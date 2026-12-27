# The PostgreSQL behind FerretDB (docker-compose.yml, sample-db-ferretdb), with sample data for trying MDBNavigator's
# MongoDB support: the database sakila (the DVD rental shop Pagila was made from, as documents in 4 collections) and the
# database demo with a million documents to show streaming and Stop.
# FerretDB keeps nothing itself: it turns MongoDB's protocol into calls of the DocumentDB extension of this server. So the
# data is loaded here, by PostgreSQL's own client, and no MongoDB tool is needed.

# Node, because it has SQLite built in (it reads Sakila's SQL files) and the app's own image is built with it already.
FROM node:22-alpine AS make
WORKDIR /make

# Sakila's SQLite port, from a fixed commit, each file checked against its SHA-256: the data can't change under us.
# https://github.com/jOOQ/sakila (BSD-2-Clause). The same files as docker/sample-db-sqlite.
ARG SAKILA_REF=1ca8d3fe07fcf95fceb64a6ea6725f3e0eb3b050
ADD --checksum=sha256:b1db76b3a5192f98493901a9ac40fecb9dba918feb5604b7ef6b74230a385f12 \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/sqlite-sakila-db/sqlite-sakila-schema.sql \
    10-sakila-schema.sql
ADD --checksum=sha256:4d69a56acbd3f60501e45737353707df0cf51fdb7fcab65cc9db3a72c8c85f34 \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/sqlite-sakila-db/sqlite-sakila-insert-data.sql \
    20-sakila-data.sql
# Goes with the documents: the licence asks for it, and they don't hold its text.
ADD --checksum=sha256:1f1f3467bc7e7ba6277f20ddd7925e2ec2165d3bd56bdaf2eb26ea84c3953279 --chmod=644 \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/LICENSE \
    /files/sakila-license.txt

COPY make-documents.mjs ./
RUN node --disable-warning=ExperimentalWarning make-documents.mjs /make /files

# PostgreSQL 17 with DocumentDB, made by FerretDB for exactly this version of FerretDB: the two are changed together
# (docker-compose.yml names the other). It also contains PostGIS (GPL); it is never part of the app's image.
FROM ghcr.io/ferretdb/postgres-documentdb:17-0.107.0-ferretdb-2.7.0

# FerretDB has had no release since 2.7.0 (November 2025), and this image is as old: PostgreSQL 17.6 and Debian's packages of
# that day. So their fixes come from the packages themselves, at every build (deploy/update.sh builds every week):
# PostgreSQL 17's current minor release, which needs no change of the data, and Debian's updates.
# Not the extensions DocumentDB is built on: they stay as FerretDB tested them (pgvector's next one is a major version).
RUN apt-get update \
    && apt-mark hold postgresql-17-cron postgresql-17-pgvector postgresql-17-postgis-3 postgresql-17-postgis-3-scripts \
        postgresql-17-rum libproj25 \
    && DEBIAN_FRONTEND=noninteractive apt-get upgrade -y --no-install-recommends -o Dpkg::Options::=--force-confold \
    && rm -rf /var/lib/apt/lists/*

# Made first, for the reason docker/sample-db-mysql/Dockerfile gives.
RUN install -d -m 755 /usr/local/share/mdbnavigator/sample
COPY --from=make --chmod=644 /files/ /usr/local/share/mdbnavigator/sample/
COPY --chmod=644 load-documents.sql 90-measurements.sql /usr/local/share/mdbnavigator/sample/
# Used only by the public demo (compose.demo.yaml).
COPY --chmod=644 demo/lock-down.sql /usr/local/share/mdbnavigator/sample/demo-lock-down.sql
# After the image's own 10-preload.sh and 20-install.sql, which set DocumentDB up. 644: the entrypoint must read it into its
# own shell, not start it.
COPY --chmod=644 load-sample.sh /docker-entrypoint-initdb.d/90-load-sample.sh

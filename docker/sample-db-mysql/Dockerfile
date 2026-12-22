# MySQL or MariaDB with sample data for trying MDBNavigator: Sakila (the DVD rental shop Pagila was made from: 16
# tables, 7 views, 6 procedures and functions) and one table of a million rows to show streaming and Stop.
# docker-compose.yml builds it twice, from the same files: for sample-db-mysql with MySQL, for sample-db-mariadb with
# SERVER_IMAGE=mariadb:11.8.
ARG SERVER_IMAGE=mysql:8.4
FROM ${SERVER_IMAGE}

# Sakila's MySQL port, from a fixed commit, each file checked against its SHA-256: the data can't change under us.
# https://github.com/jOOQ/sakila (BSD-2-Clause; the schema has MySQL AB's own BSD licence at its top).
# Not the commit of docker/sample-db-mssql, ca41f9e: its MySQL data loads on neither server (a foreign key's two columns
# get different types). 1ca8d3f (2026-04-12) is the newest commit of mysql-sakila-db, and its tables are all InnoDB.
ARG SAKILA_REF=1ca8d3fe07fcf95fceb64a6ea6725f3e0eb3b050

# The folder is made first: ADD and COPY --chmod would give a folder they create the file's mode, and 644 can't be
# entered. Not /docker-entrypoint-initdb.d: the images would run the files there as root (load-sample.sh says why not).
RUN install -d -m 755 /usr/local/share/mdbnavigator/sample

ADD --chmod=644 \
    --checksum=sha256:f2c41c3bf6d6c239941b4f98fb37afad21f6be12b82bf586202529a793ccc2ee \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/mysql-sakila-db/mysql-sakila-schema.sql \
    /usr/local/share/mdbnavigator/sample/10-sakila-schema.sql
ADD --chmod=644 \
    --checksum=sha256:353ef858e4d2d1a60549969283434da15b905aef3ca7099d82b649b75f8de99f \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/mysql-sakila-db/mysql-sakila-insert-data.sql \
    /usr/local/share/mdbnavigator/sample/20-sakila-data.sql

# Ours, after Sakila, and the script that loads both at the first start. 644: the entrypoint must read it, not start it.
COPY --chmod=644 90-measurements.sql /usr/local/share/mdbnavigator/sample/
COPY --chmod=644 load-sample.sh /docker-entrypoint-initdb.d/
# Used only by the public demo (compose.demo.yaml).
COPY --chmod=644 demo/lock-down.sql /usr/local/share/mdbnavigator/sample/demo-lock-down.sql

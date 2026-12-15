# SQL Server 2022 with sample data for trying MDBNavigator: Sakila (the DVD rental shop Pagila was made from: 16
# tables and 5 views) and one table of a million rows to show streaming and Stop. docker-compose.yml runs this image
# twice, in the profile mssql: as the server (sample-db-mssql) and as the one-shot loader (sample-db-mssql-load),
# which runs load-sample.sh against it. SQL Server's image has no init-script folder like PostgreSQL's.
# The 2022 line, with its cumulative updates: the scripts are plain T-SQL that every 2022 update loads. Only for
# amd64: Microsoft publishes no arm64 image (docker-compose.yml sets the platform).
FROM mcr.microsoft.com/mssql/server:2022-latest

# Sakila's SQL Server port, from a fixed commit, each file checked against its SHA-256: the data can't change under
# us. https://github.com/jOOQ/sakila (BSD-2-Clause; the port itself says "License: BSD, Copyright DB Software
# Laboratory"). ca41f9e (2022-08-15) is the last commit that changed sql-server-sakila-db.
ARG SAKILA_REF=ca41f9ef126987113b04c92d9c43b05a7592bc8a

# The image runs as mssql; preparing the files needs root, until USER mssql at the end. The folder is made first:
# ADD and COPY --chmod would give a folder they create the file's mode, and 644 can't be entered.
USER root
RUN install -d -m 755 /usr/local/share/mdbnavigator/sample

ADD --chmod=644 \
    --checksum=sha256:994d6f2c71aa7c25a7d661ba59c1d8125fac7fe112724231bfebd1fa4ea7e03b \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/sql-server-sakila-db/sql-server-sakila-schema.sql \
    /usr/local/share/mdbnavigator/sample/10-sakila-schema.sql
ADD --chmod=644 \
    --checksum=sha256:dff7b90da9a6a937aa7bbec30f3b53a65bbaeb83b18048f79b979e312b2f5b42 \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/sql-server-sakila-db/sql-server-sakila-insert-data.sql \
    /usr/local/share/mdbnavigator/sample/20-sakila-data.sql
# Sakila's data is one batch of 46,000 inserts, which SQL Server can't compile within its 2 GB (error 701). A GO
# after each statement (each ends with a line holding only ";"), after the check, makes them small batches.
RUN sed -i 's/^;$/;\nGO/' /usr/local/share/mdbnavigator/sample/20-sakila-data.sql

# Ours, after Sakila, and the loader.
COPY --chmod=644 90-measurements.sql 95-sample-login.sql /usr/local/share/mdbnavigator/sample/
COPY --chmod=755 load-sample.sh /usr/local/share/mdbnavigator/load-sample.sh
# Used only by compose.demo.yaml: the read-only login and the limits for strangers.
COPY --chmod=644 demo/lock-down.sql /usr/local/share/mdbnavigator/demo-lock-down.sql

USER mssql

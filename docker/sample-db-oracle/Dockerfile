# Oracle Database Free with sample data for trying MDBNavigator: Sakila (the DVD rental shop Pagila was made from: 16
# tables, 5 views, 2 packages) and one table of a million rows to show streaming and Stop. docker-compose.yml builds it for
# sample-db-oracle, in the profile oracle.
# Oracle Free is not open source: Oracle's own free licence covers it, which whoever starts it accepts
# (https://www.oracle.com/downloads/licenses/oracle-free-license.html). Never part of the app's image.
# The image the API tests use too, for x86-64 and ARM. "faststart" has its database unpacked already: a larger download,
# but the first start needs seconds for it, not minutes.
FROM gvenzl/oracle-free:23-slim-faststart

# Sakila's Oracle port, from a fixed commit, each file checked against its SHA-256: the data can't change under us.
# https://github.com/jOOQ/sakila (BSD-2-Clause; the port itself says "License: BSD, Copyright DB Software Laboratory").
# The commit of docker/sample-db-mysql.
ARG SAKILA_REF=1ca8d3fe07fcf95fceb64a6ea6725f3e0eb3b050

# The folder is made first: ADD and COPY --chmod would give a folder they create the file's mode, and 644 can't be
# entered. Not /container-entrypoint-initdb.d: the image would run the files there as SYS (load-sample.sh says why not).
# Below /opt/oracle, because the image runs as the user oracle, who may write there.
RUN mkdir -p /opt/oracle/mdbnavigator/sample

ADD --chmod=644 \
    --checksum=sha256:6d8943ba87103fcf50356e63727fd2b5be009b2061cfcec1a22db4054d809aa0 \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/oracle-sakila-db/oracle-sakila-schema.sql \
    /opt/oracle/mdbnavigator/sample/10-sakila-schema.sql
ADD --chmod=644 \
    --checksum=sha256:f77ccbb8af54b2e452757815b2f15aac25d09a1b2f53de2a36386dff75b34e44 \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/oracle-sakila-db/oracle-sakila-schema-pl-sql.sql \
    /opt/oracle/mdbnavigator/sample/20-sakila-packages.sql
ADD --chmod=644 \
    --checksum=sha256:c3705e8940f48fb849f18be29d4c76f0c74fe01d4e20c686421a4cdc19a1460b \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/oracle-sakila-db/oracle-sakila-insert-data.sql \
    /opt/oracle/mdbnavigator/sample/30-sakila-data.sql

# Ours, and the script that loads it all at the first start.
COPY --chmod=644 40-after-sakila.sql 90-measurements.sql /opt/oracle/mdbnavigator/sample/
COPY --chmod=755 load-sample.sh /container-entrypoint-initdb.d/

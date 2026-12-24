# SQLite files with sample data for trying MDBNavigator: sakila.db (Sakila, the DVD rental shop Pagila was made from: 16
# tables and 5 views) and demo.db with one table of a million rows to show streaming and Stop. SQLite has no server, so
# the image only holds the files: docker-compose.yml runs it once at every start, to copy them into a volume that the
# app reads (copy-files.sh). For an app that runs outside Docker, this writes them to a folder of this machine:
#   docker build --target files --output <folder> docker/sample-db-sqlite

# Node, because it has SQLite built in and the app's own image is built with it already.
FROM node:22-alpine AS make
WORKDIR /make

# Sakila's SQLite port, from a fixed commit, each file checked against its SHA-256: the data can't change under us.
# https://github.com/jOOQ/sakila (BSD-2-Clause; the port itself says "License: BSD, Copyright DB Software Laboratory").
# The commit of docker/sample-db-mysql.
ARG SAKILA_REF=1ca8d3fe07fcf95fceb64a6ea6725f3e0eb3b050
ADD --checksum=sha256:b1db76b3a5192f98493901a9ac40fecb9dba918feb5604b7ef6b74230a385f12 \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/sqlite-sakila-db/sqlite-sakila-schema.sql \
    10-sakila-schema.sql
ADD --checksum=sha256:4d69a56acbd3f60501e45737353707df0cf51fdb7fcab65cc9db3a72c8c85f34 \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/sqlite-sakila-db/sqlite-sakila-insert-data.sql \
    20-sakila-data.sql
# Goes with the files: the licence asks for it, and in the finished files its text is nowhere else.
ADD --checksum=sha256:1f1f3467bc7e7ba6277f20ddd7925e2ec2165d3bd56bdaf2eb26ea84c3953279 --chmod=644 \
    https://raw.githubusercontent.com/jOOQ/sakila/${SAKILA_REF}/LICENSE \
    /files/sakila-license.txt

COPY 90-measurements.sql make-files.mjs ./
RUN node --disable-warning=ExperimentalWarning make-files.mjs /make /files

FROM scratch AS files
COPY --from=make /files/ /

FROM alpine:3
COPY --from=files / /sample/
COPY --chmod=755 copy-files.sh /usr/local/bin/
CMD ["copy-files.sh"]

# TLS check

A script that checks the encryption options of database connections (plan 2.9, [docs/security.md](../../docs/security.md)) with **real certificates and the real app image**. The unit and API tests can't do this: a certificate that is accepted must come from an authority the app trusts, and that would mean changing the trust store of the machine that runs the tests. They cover everything else (what is refused, the fields, the messages).

The script makes its own certificate authority and a server certificate for `db.example.test`, starts PostgreSQL 17 and SQL Server 2022 with that certificate (the certificate is also for `mysql.example.test`, `mariadb.example.test`, `mongo.example.test`, `oracle.example.test` and `plain-oracle.example.test`), later MySQL 8.4 twice (once without TLS) and MariaDB 11.8 with it, then MongoDB 8.0 twice (once asking clients for a certificate too), then Oracle Free with nginx in front of it, and two containers of the app image: one with the authority in `/app/ca-certificates` (the folder that is read through `SSL_CERT_DIR`, see the README) and one without. It signs in with `curl` and makes twenty-nine connections:

| App | Connect | Expect |
|---|---|---|
| with the authority | PostgreSQL `db.example.test`, `verify-full` | 200 |
| with the authority | PostgreSQL `other.example.test` (the same server), `verify-full`, right after the line above | 400, the certificate isn't for `other.example.test` |
| with the authority | PostgreSQL `other.example.test`, `require` | 200 |
| with the authority | SQL Server `mssql.example.test`, check on, certificate name `db.example.test` | 200 |
| with the authority | SQL Server `mssql.example.test`, check on | 400, the certificate isn't for `mssql.example.test` |
| with the authority | SQL Server `other-mssql.example.test`, default (not checked) | 200 |
| without it | PostgreSQL `db.example.test`, `verify-full` | 400, not from an authority this server trusts |
| without it | PostgreSQL `db.example.test`, `prefer` | 200 |
| with the authority | MySQL `mysql.example.test`, `verify-full` | 200 |
| with the authority | MySQL `other-mysql.example.test` (the same server), `verify-full`, right after the line above | 400, the certificate isn't for `other-mysql.example.test` |
| with the authority | MySQL `other-mysql.example.test`, `require` | 200 |
| with the authority | MariaDB `mariadb.example.test`, `verify-full` | 200 |
| with the authority | MariaDB `other-mariadb.example.test` (the same server), `verify-full` | 400, the certificate isn't for `other-mariadb.example.test` |
| with the authority | MySQL without TLS `plain-mysql.example.test`, `prefer` | 400, the account's sign-in method needs an encrypted connection |
| with the authority | MySQL without TLS `plain-mysql.example.test`, `verify-full` | 400, `Server does not support SSL` |
| without it | MySQL `mysql.example.test`, `verify-full` | 400, not from an authority this server trusts |
| without it | MariaDB `mariadb.example.test`, `verify-full` | 400, not from an authority this server trusts |
| without it | MySQL `mysql.example.test`, `prefer` | 200 |
| with the authority | MongoDB `mongo.example.test`, `verify-full` | 200 |
| with the authority | MongoDB `other-mongo.example.test` (the same server), `verify-full`, right after the line above | 400, the certificate isn't for `other-mongo.example.test` |
| with the authority | MongoDB `other-mongo.example.test`, `require` | 200 |
| without it | MongoDB `mongo.example.test`, `prefer` (the server takes nothing without TLS) | 200 |
| without it | MongoDB `mongo.example.test`, `verify-full` | 400, not from an authority this server trusts |
| with the authority | MongoDB `strict-mongo.example.test`, `require` | 400, the server asks for a client certificate |
| with the authority | Oracle `oracle.example.test`, port 2484 (nginx), `verify-full` | 200 |
| with the authority | Oracle `other-oracle.example.test` (the same server), `verify-full`, right after the line above | 400, the certificate isn't for `other-oracle.example.test` |
| without it | Oracle `oracle.example.test`, `verify-full` | 400, not from an authority this server trusts |
| with the authority | Oracle without TLS `plain-oracle.example.test`, port 1521, `verify-full` | 400, the server doesn't answer with TLS |
| with the authority | Oracle without TLS `plain-oracle.example.test`, port 1521, `require` | 200 |

The second line is the one that guards the data sources: the first line left a pooled connection that was checked for `db.example.test`, and the pool must not hand it out for another name at the same address. The same holds for the MySQL pair, and for the first two MongoDB lines, whose clients the app shares between requests, and for the first two Oracle lines, whose driver pools connections.

The MySQL and MariaDB servers start after the check of PostgreSQL and SQL Server is over, and the script removes those two first: SQL Server alone needs about 2 GB, and a PC with 4 GB for Docker can't hold all four. MongoDB comes after MySQL and MariaDB are gone, and Oracle last, after MongoDB. The app has no limit on connects (`RateLimiting__ConnectsPerMinute=0`): it makes more than the 10 a minute allowed by default. The server without TLS is there because a MySQL account on the default sign-in method can't sign in to it from another machine; the API tests can't show that (their containers are on a loopback address, where the driver signs in anyway).

**Oracle's TLS is nginx's** (`nginx:stable-alpine`, BSD-2-Clause). An Oracle listener needs its certificate in an Oracle wallet, and the image can't make one: it has no Java. nginx ends TLS and passes the bytes on to the server's port 1521. The app's side is the same as with a listener that does TLS itself.

Each check prints one line (`ok`, or `FAIL` with what came back). The script exits with 1 if any check failed, and 0 when all are fine. Progress messages go to stderr.

## What it needs

- Docker, `openssl` and `curl`. It works in Git Bash on Windows (files go into the containers with `docker cp`, not bind mounts).
- About 2.6 GB of memory for Oracle, and the images `postgres:17-alpine`, `mcr.microsoft.com/mssql/server:2022-latest`, `mysql:8.4`, `mariadb:11.8`, `mongo:8.0`, `gvenzl/oracle-free:23-slim-faststart` and `nginx:stable-alpine`.
- An app image to test: `docker build -t mdbnavigator:tls-check-test .` from the repository root. Don't use a tag you want to keep; the script only starts containers from it.

## Running it

```sh
bash tools/tls-check/check.sh mdbnavigator:tls-check-test
```

It takes a few minutes once the images are there. Everything it creates is named `tls-check-<process id>` (containers, network) and a temporary folder; a `trap` removes all of it at the end, also after a failure or Ctrl+C. Nothing else is touched, and no published port is fixed: the apps get random ones on 127.0.0.1.

CI runs it in the `image` job, after the demo's SQL Server has been taken down: `bash tools/tls-check/check.sh mdbnavigator:ci`.

## What it doesn't cover

- **SQL Server's Strict** (TDS 8.0): SQL Server 2022's Linux container refuses every strict login ("A valid TLS certificate is not configured to accept strict (TDS 8.0 and above) connections"), with every certificate tried. The client side was checked against a fake TLS server only. Strict is untested against a real server.
- **Revocation** isn't checked by the app, so it isn't tested.

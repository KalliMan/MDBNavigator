# TLS check

A script that checks the encryption options of database connections (plan 2.9, [docs/security.md](../../docs/security.md)) with **real certificates and the real app image**. The unit and API tests can't do this: a certificate that is accepted must come from an authority the app trusts, and that would mean changing the trust store of the machine that runs the tests. They cover everything else (what is refused, the fields, the messages).

The script makes its own certificate authority and a server certificate for `db.example.test`, starts PostgreSQL 17 and SQL Server 2022 with that certificate, and two containers of the app image: one with the authority in `/app/ca-certificates` (the folder that is read through `SSL_CERT_DIR`, see the README) and one without. It signs in with `curl` and makes eight connections:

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

The second line is the one that guards the data sources: the first line left a pooled connection that was checked for `db.example.test`, and the pool must not hand it out for another name at the same address.

Each check prints one line (`ok`, or `FAIL` with what came back). The script exits with 1 if any check failed, and 0 when all are fine. Progress messages go to stderr.

## What it needs

- Docker, `openssl` and `curl`. It works in Git Bash on Windows (files go into the containers with `docker cp`, not bind mounts).
- About 2 GB of memory for SQL Server, and the images `postgres:17-alpine` and `mcr.microsoft.com/mssql/server:2022-latest`.
- An app image to test: `docker build -t mdbnavigator:tls-check-test .` from the repository root. Don't use a tag you want to keep; the script only starts containers from it.

## Running it

```sh
bash tools/tls-check/check.sh mdbnavigator:tls-check-test
```

It takes about half a minute once the images are there. Everything it creates is named `tls-check-<process id>` (containers, network) and a temporary folder; a `trap` removes all of it at the end, also after a failure or Ctrl+C. Nothing else is touched, and no published port is fixed: the apps get random ones on 127.0.0.1.

CI runs it in the `image` job, after the demo's SQL Server has been taken down: `bash tools/tls-check/check.sh mdbnavigator:ci`.

## What it doesn't cover

- **SQL Server's Strict** (TDS 8.0): SQL Server 2022's Linux container refuses every strict login ("A valid TLS certificate is not configured to accept strict (TDS 8.0 and above) connections"), with every certificate tried. The client side was checked against a fake TLS server only. Strict is untested against a real server.
- **Revocation** isn't checked by the app, so it isn't tested.

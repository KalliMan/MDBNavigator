#!/bin/bash
# Checks the encryption options (plan 2.9) with real certificates and the real app image: the side the unit and API tests
# can't reach, because they would need a certificate authority in the machine's trust store. A made-up authority signs a
# PostgreSQL, a SQL Server, a MySQL, a MariaDB, a MongoDB and an Oracle certificate; one app container has that authority in /app/ca-certificates, the other has not.
# Oracle's is held by nginx in front of it: a listener needs its certificate in an Oracle wallet, which the image can't make.
#   bash tools/tls-check/check.sh <app image>        e.g.  bash tools/tls-check/check.sh mdbnavigator:local
# Prints one line per check ("ok" or "FAIL") and exits 1 if any failed. Needs Docker, openssl and curl; works in Git Bash.
# Everything it makes is named tls-check-<pid> and removed at the end. It needs about 2.6 GB of memory: Oracle's. PostgreSQL
# and SQL Server are removed before MySQL and MariaDB start, those before MongoDB, and MongoDB before Oracle.
set -eu

# Git Bash would turn the container paths below (/certs, /app/...) into Windows paths.
export MSYS_NO_PATHCONV=1

image=${1:?usage: bash tools/tls-check/check.sh <app image>}
run=tls-check-$$
start_dir=$(pwd)
work=$(mktemp -d)
failed=0

cleanup() {
    docker rm -f "$run-pg" "$run-mssql" "$run-app-ca" "$run-app-plain" >/dev/null 2>&1 || true
    # -v: the MySQL, MariaDB, MongoDB and Oracle images make unnamed volumes.
    docker rm -fv "$run-mysql" "$run-mysql-plain" "$run-mariadb" "$run-mongo" "$run-mongo-strict" >/dev/null 2>&1 || true
    docker rm -fv "$run-oracle" "$run-oracle-tls" >/dev/null 2>&1 || true
    docker network rm "$run" >/dev/null 2>&1 || true
    cd "$start_dir"
    rm -rf "$work"
}
trap cleanup EXIT
trap 'exit 1' HUP INT TERM

say() { echo "$@" >&2; }

# Host paths are relative to this folder: docker.exe on Windows can't read Git Bash's /tmp.
cd "$work"

# --- 1. A certificate authority and one server certificate, for db.example.test ---
say "Making the certificates"
openssl req -x509 -newkey rsa:2048 -nodes -keyout ca.key -out ca.crt -days 3 -subj "/CN=tls-check authority" \
    -addext "basicConstraints=critical,CA:TRUE" -addext "keyUsage=critical,keyCertSign,cRLSign" 2>/dev/null
openssl req -newkey rsa:2048 -nodes -keyout srv.key -out srv.csr -subj "/CN=db.example.test" 2>/dev/null
printf 'subjectAltName=DNS:db.example.test,DNS:mysql.example.test,DNS:mariadb.example.test,DNS:mongo.example.test,DNS:oracle.example.test,DNS:plain-oracle.example.test\nextendedKeyUsage=serverAuth\n' > srv.ext
openssl x509 -req -in srv.csr -CA ca.crt -CAkey ca.key -CAcreateserial -out srv.crt -days 3 -extfile srv.ext 2>/dev/null
# What goes into the servers: not the authority's key.
mkdir server
printf '[network]\ntlscert = /var/opt/mssql/tls/srv.crt\ntlskey = /var/opt/mssql/tls/srv.key\n# SqlClient\047s logins are dropped with 1.3.\ntlsprotocols = 1.2\n' > server/mssql.conf
cp srv.crt srv.key ca.crt server/
# mongod wants the certificate and its key in one file.
cat srv.crt srv.key > server/srv.pem
chmod 644 ca.crt server/*

pg_password=Tls-check-pg-1
sa_password=Tls-check-sa-1
admin_email=tls-check@example.test
admin_password=tls-check-only-password

docker network create "$run" >/dev/null

# --- 2. The servers and the two apps, all on one network ---
# The files are copied in with docker cp (a bind mount of a Git Bash path doesn't work) before the container starts.
say "Starting PostgreSQL and SQL Server with TLS"
# Both aliases lead to the same server: the certificate is for db.example.test only.
docker create --name "$run-pg" --network "$run" --network-alias db.example.test --network-alias other.example.test \
    -e POSTGRES_PASSWORD="$pg_password" --entrypoint sh postgres:17-alpine -c '
        mkdir /ssl && cp /certs/srv.crt /certs/srv.key /ssl/ && chown postgres /ssl/srv.crt /ssl/srv.key && chmod 600 /ssl/srv.key
        exec docker-entrypoint.sh postgres -c ssl=on -c ssl_cert_file=/ssl/srv.crt -c ssl_key_file=/ssl/srv.key' >/dev/null
docker cp server "$run-pg:/certs"
docker start "$run-pg" >/dev/null

# The certificate is for db.example.test, but this server is reached as mssql.example.test: the name must not match.
docker create --name "$run-mssql" --network "$run" --network-alias mssql.example.test --network-alias other-mssql.example.test \
    --user root -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD="$sa_password" --entrypoint sh mcr.microsoft.com/mssql/server:2022-latest -c '
        mkdir -p /var/opt/mssql/tls && cp /certs/srv.crt /certs/srv.key /var/opt/mssql/tls/ && cp /certs/mssql.conf /var/opt/mssql/mssql.conf
        chown -R 10001 /var/opt/mssql && chmod 400 /var/opt/mssql/tls/srv.key
        exec setpriv --reuid=10001 --regid=0 --clear-groups /opt/mssql/bin/sqlservr' >/dev/null
docker cp server "$run-mssql:/certs"
docker start "$run-mssql" >/dev/null

say "Starting the two apps"
for app in ca plain; do
    # Sign-up closed: the connection guard then allows private hosts such as these containers.
    # The rate limits are off: one app now makes 21 connects, more than the 10 a minute allowed by default.
    docker create --name "$run-app-$app" --network "$run" -p 127.0.0.1::8080 \
        -e RateLimiting__ConnectsPerMinute=0 -e RateLimiting__FailedConnectsBeforeWait=0 \
        -e Auth__SignUp=Closed -e Auth__Admin__Email="$admin_email" -e Auth__Admin__Password="$admin_password" "$image" >/dev/null
done
docker cp ca.crt "$run-app-ca:/app/ca-certificates/ca.crt"
docker start "$run-app-ca" "$run-app-plain" >/dev/null

port_of() { docker port "$1" 8080/tcp | head -n 1 | sed 's/.*://'; }
ca_port=$(port_of "$run-app-ca")
plain_port=$(port_of "$run-app-plain")

say "Waiting for everything to be ready"
ready=
for _ in $(seq 1 90); do
    if docker exec "$run-pg" pg_isready -h 127.0.0.1 -U postgres >/dev/null 2>&1 \
        && docker exec "$run-mssql" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "$sa_password" -Q "select 1" >/dev/null 2>&1 \
        && curl -fsS "http://127.0.0.1:$ca_port/health" >/dev/null 2>&1 \
        && curl -fsS "http://127.0.0.1:$plain_port/health" >/dev/null 2>&1; then
        ready=yes
        break
    fi
    sleep 2
done
if [ -z "$ready" ]; then
    echo "Not ready in time." >&2
    docker logs "$run-pg" 2>&1 | tail -n 20 >&2
    docker logs "$run-mssql" 2>&1 | tail -n 20 >&2
    docker logs "$run-app-ca" 2>&1 | tail -n 20 >&2
    exit 1
fi

# --- 3. Sign in, connect, compare ---
# The session cookie is Secure and this is plain HTTP, so it is sent by hand.
sign_in() {
    curl -fsS -D - -o /dev/null -H 'Content-Type: application/json' \
        -d "{\"email\":\"$admin_email\",\"password\":\"$admin_password\"}" "http://127.0.0.1:$1/api/auth/login?useCookies=true" \
        | tr -d '\r' | sed -n 's/^[Ss]et-[Cc]ookie: \([^;]*\);.*/\1/p' | sed ':a;N;$!ba;s/\n/; /g'
}
ca_cookie=$(sign_in "$ca_port")
plain_cookie=$(sign_in "$plain_port")

# check <label> <app: ca|plain> <expected status> <expected text in the answer, or empty> <json body>
check() {
    local label=$1 app=$2 expected=$3 text=$4 body=$5 port cookie status answer
    if [ "$app" = ca ]; then port=$ca_port cookie=$ca_cookie; else port=$plain_port cookie=$plain_cookie; fi
    status=$(curl -sS -o answer.json -w '%{http_code}' -H "Cookie: $cookie" -H 'id: tls-check-tab' -H 'Content-Type: application/json' \
        -d "$body" "http://127.0.0.1:$port/api/databaseConnection/connect")
    # The API writes ' and " as \u0027 and \u0022 in its JSON.
    answer=$(sed 's/\\u0027/'"'"'/g; s/\\u0022/"/g' answer.json)
    if [ "$status" = "$expected" ] && { [ -z "$text" ] || printf '%s' "$answer" | grep -qF -- "$text"; }; then
        echo "ok   $label: $status"
    else
        echo "FAIL $label: expected $expected${text:+ with '$text'}, got $status: $answer"
        failed=1
    fi
}

postgres() { # <host> <mode>
    printf '{"serverType":"PostgreSQL","serverName":"%s","port":5432,"userName":"postgres","password":"%s","databaseName":"postgres","encryption":"%s"}' "$1" "$pg_password" "$2"
}
sql_server() { # <host> <extra json fields, with a leading comma, or empty>
    printf '{"serverType":"MS SQL Server","serverName":"%s","port":1433,"userName":"sa","password":"%s","databaseName":"master"%s}' "$1" "$sa_password" "$2"
}

check "with CA: PostgreSQL db.example.test, verify-full" ca 200 "" "$(postgres db.example.test verify-full)"
# Right after the line above, which opened (and pooled) a connection checked for db.example.test: the pool must not hand
# it over for another name at the same address.
check "with CA: PostgreSQL other.example.test, verify-full (wrong name)" ca 400 'isn'"'"'t for "other.example.test"' "$(postgres other.example.test verify-full)"
check "with CA: PostgreSQL other.example.test, require" ca 200 "" "$(postgres other.example.test require)"
check "with CA: SQL Server mssql.example.test, check on, certificate name db.example.test" ca 200 "" \
    "$(sql_server mssql.example.test ',"encryption":"mandatory","trustServerCertificate":false,"hostNameInCertificate":"db.example.test"')"
check "with CA: SQL Server mssql.example.test, check on (wrong name)" ca 400 'isn'"'"'t for "mssql.example.test"' \
    "$(sql_server mssql.example.test ',"encryption":"mandatory","trustServerCertificate":false')"
check "with CA: SQL Server other-mssql.example.test, default" ca 200 "" "$(sql_server other-mssql.example.test '')"
check "without CA: PostgreSQL db.example.test, verify-full (unknown authority)" plain 400 "isn't from an authority" "$(postgres db.example.test verify-full)"
check "without CA: PostgreSQL db.example.test, prefer" plain 200 "" "$(postgres db.example.test prefer)"

# --- 4. MySQL and MariaDB ---
# The first servers are removed first: this machine's memory is the limit, not the order of the checks.
say "Removing PostgreSQL and SQL Server, starting MySQL and MariaDB"
docker rm -fv "$run-pg" "$run-mssql" >/dev/null
my_password=Tls-check-my-1
small_mysql="--innodb-buffer-pool-size=32M --innodb-redo-log-capacity=16M --mysqlx=OFF --table-open-cache=400 --skip-log-bin"
tls_files="--ssl-cert=/certs/srv.crt --ssl-key=/certs/srv.key"
# The second name of each leads to the same server: the certificate isn't for it. $small_mysql and $tls_files are lists.
# shellcheck disable=SC2086
{
    docker create --name "$run-mysql" --network "$run" --network-alias mysql.example.test --network-alias other-mysql.example.test \
        -e MYSQL_ROOT_PASSWORD="$my_password" mysql:8.4 $tls_files $small_mysql >/dev/null
    # An empty --tls-version switches TLS off.
    docker create --name "$run-mysql-plain" --network "$run" --network-alias plain-mysql.example.test \
        -e MYSQL_ROOT_PASSWORD="$my_password" mysql:8.4 --tls-version= $small_mysql >/dev/null
    docker create --name "$run-mariadb" --network "$run" --network-alias mariadb.example.test --network-alias other-mariadb.example.test \
        -e MARIADB_ROOT_PASSWORD="$my_password" mariadb:11.8 $tls_files --innodb-buffer-pool-size=32M >/dev/null
}
docker cp server "$run-mysql:/certs"
docker cp server "$run-mariadb:/certs"
docker start "$run-mysql" "$run-mysql-plain" "$run-mariadb" >/dev/null

# 127.0.0.1, because the image's temporary first server listens on no port. A ping doesn't sign in: a sign-in to the
# server without TLS could put the account into its cache, and then the app's sign-in without TLS would work.
ready=
for _ in $(seq 1 90); do
    if docker exec "$run-mysql" mysqladmin ping -h 127.0.0.1 --silent >/dev/null 2>&1 \
        && docker exec "$run-mysql-plain" mysqladmin ping -h 127.0.0.1 --silent >/dev/null 2>&1 \
        && docker exec "$run-mariadb" mariadb-admin ping -h 127.0.0.1 --silent >/dev/null 2>&1; then
        ready=yes
        break
    fi
    sleep 2
done
if [ -z "$ready" ]; then
    echo "MySQL or MariaDB was not ready in time." >&2
    for server in mysql mysql-plain mariadb; do docker logs "$run-$server" 2>&1 | tail -n 20 >&2; done
    exit 1
fi

my_sql() { # <host> <mode>
    printf '{"serverType":"MySQL","serverName":"%s","port":3306,"userName":"root","password":"%s","databaseName":"mysql","encryption":"%s"}' "$1" "$my_password" "$2"
}

check "with CA: MySQL mysql.example.test, verify-full" ca 200 "" "$(my_sql mysql.example.test verify-full)"
# Right after the line above, as for PostgreSQL: the pool must not hand its checked connection over for another name.
check "with CA: MySQL other-mysql.example.test, verify-full (wrong name)" ca 400 'isn'"'"'t for "other-mysql.example.test"' "$(my_sql other-mysql.example.test verify-full)"
check "with CA: MySQL other-mysql.example.test, require" ca 200 "" "$(my_sql other-mysql.example.test require)"
check "with CA: MariaDB mariadb.example.test, verify-full" ca 200 "" "$(my_sql mariadb.example.test verify-full)"
check "with CA: MariaDB other-mariadb.example.test, verify-full (wrong name)" ca 400 'isn'"'"'t for "other-mariadb.example.test"' "$(my_sql other-mariadb.example.test verify-full)"
check "with CA: MySQL without TLS plain-mysql.example.test, prefer" ca 400 "needs an encrypted connection" "$(my_sql plain-mysql.example.test prefer)"
check "with CA: MySQL without TLS plain-mysql.example.test, verify-full" ca 400 "Server does not support SSL" "$(my_sql plain-mysql.example.test verify-full)"
check "without CA: MySQL mysql.example.test, verify-full (unknown authority)" plain 400 "isn't from an authority" "$(my_sql mysql.example.test verify-full)"
check "without CA: MariaDB mariadb.example.test, verify-full (unknown authority)" plain 400 "isn't from an authority" "$(my_sql mariadb.example.test verify-full)"
check "without CA: MySQL mysql.example.test, prefer" plain 200 "" "$(my_sql mysql.example.test prefer)"

# --- 5. MongoDB ---
say "Removing MySQL and MariaDB, starting MongoDB"
docker rm -fv "$run-mysql" "$run-mysql-plain" "$run-mariadb" >/dev/null
mongo_password=Tls-check-mongo-1
# mongod wants an authority's certificate next to its own. Then it asks clients for one too, unless it is told that they may have none.
mongo_tls="--wiredTigerCacheSizeGB 0.25 --tlsMode requireTLS --tlsCertificateKeyFile /certs/srv.pem --tlsCAFile /certs/ca.crt"
# $mongo_tls is a list.
# shellcheck disable=SC2086
{
    docker create --name "$run-mongo" --network "$run" --network-alias mongo.example.test --network-alias other-mongo.example.test \
        -e MONGO_INITDB_ROOT_USERNAME=root -e MONGO_INITDB_ROOT_PASSWORD="$mongo_password" mongo:8.0 \
        $mongo_tls --tlsAllowConnectionsWithoutCertificates >/dev/null
    docker create --name "$run-mongo-strict" --network "$run" --network-alias strict-mongo.example.test mongo:8.0 $mongo_tls >/dev/null
}
docker cp server "$run-mongo:/certs"
docker cp server "$run-mongo-strict:/certs"
docker start "$run-mongo" "$run-mongo-strict" >/dev/null

# With a sign-in: the image makes its user with a first server that takes no TLS, and starts the real one afterwards.
# The strict one has no user and lets nobody in without a certificate of their own, so its open port is all there is to wait for.
ready=
for _ in $(seq 1 90); do
    if docker exec "$run-mongo" mongosh --quiet --tls --tlsAllowInvalidCertificates -u root -p "$mongo_password" --eval 'db.adminCommand("listDatabases").ok' >/dev/null 2>&1 \
        && docker exec "$run-mongo-strict" bash -c '</dev/tcp/127.0.0.1/27017' >/dev/null 2>&1; then
        ready=yes
        break
    fi
    sleep 2
done
if [ -z "$ready" ]; then
    echo "MongoDB was not ready in time." >&2
    for server in mongo mongo-strict; do docker logs "$run-$server" 2>&1 | tail -n 20 >&2; done
    exit 1
fi

mongo() { # <host> <mode>
    printf '{"serverType":"MongoDB","serverName":"%s","port":27017,"userName":"root","password":"%s","encryption":"%s"}' "$1" "$mongo_password" "$2"
}

check "with CA: MongoDB mongo.example.test, verify-full" ca 200 "" "$(mongo mongo.example.test verify-full)"
# Right after the line above, as for PostgreSQL: the client that was checked for one name must not serve another.
check "with CA: MongoDB other-mongo.example.test, verify-full (wrong name)" ca 400 'isn'"'"'t for "other-mongo.example.test"' "$(mongo other-mongo.example.test verify-full)"
check "with CA: MongoDB other-mongo.example.test, require" ca 200 "" "$(mongo other-mongo.example.test require)"
# This server takes nothing without TLS, so prefer must have found it.
check "without CA: MongoDB mongo.example.test, prefer" plain 200 "" "$(mongo mongo.example.test prefer)"
check "without CA: MongoDB mongo.example.test, verify-full (unknown authority)" plain 400 "isn't from an authority" "$(mongo mongo.example.test verify-full)"
check "with CA: MongoDB strict-mongo.example.test, require (asks for a client certificate)" ca 400 "asks for a client certificate" "$(mongo strict-mongo.example.test require)"

# --- 6. Oracle ---
say "Removing MongoDB, starting Oracle and nginx in front of it"
docker rm -fv "$run-mongo" "$run-mongo-strict" >/dev/null
oracle_password=Tls-check-ora-1
# Its own port 1521 speaks no TLS. plain-oracle.example.test is that one.
docker run -d --name "$run-oracle" --network "$run" --network-alias plain-oracle.example.test \
    -e ORACLE_PASSWORD="$oracle_password" -e APP_USER=tlscheck -e APP_USER_PASSWORD="$oracle_password" \
    gvenzl/oracle-free:23-slim-faststart >/dev/null
# nginx ends TLS and passes the bytes on. It looks the Oracle container up when it starts, so that one comes first.
# The certificate is for oracle.example.test, not for other-oracle.example.test.
printf 'events {}\nstream { server { listen 2484 ssl; ssl_certificate /certs/srv.crt; ssl_certificate_key /certs/srv.key; proxy_pass %s:1521; } }\n' \
    "$run-oracle" > nginx.conf
docker create --name "$run-oracle-tls" --network "$run" --network-alias oracle.example.test --network-alias other-oracle.example.test \
    nginx:stable-alpine >/dev/null
docker cp server "$run-oracle-tls:/certs"
docker cp nginx.conf "$run-oracle-tls:/etc/nginx/nginx.conf"
docker start "$run-oracle-tls" >/dev/null

ready=
for _ in $(seq 1 150); do
    if docker logs "$run-oracle" 2>&1 | grep -q "DATABASE IS READY TO USE!" \
        && docker exec "$run-oracle-tls" sh -c 'nc -z 127.0.0.1 2484' >/dev/null 2>&1; then
        ready=yes
        break
    fi
    sleep 2
done
if [ -z "$ready" ]; then
    echo "Oracle or nginx was not ready in time." >&2
    for server in oracle oracle-tls; do docker logs "$run-$server" 2>&1 | tail -n 20 >&2; done
    exit 1
fi

oracle() { # <host> <port> <mode>
    printf '{"serverType":"Oracle","serverName":"%s","port":%s,"userName":"tlscheck","password":"%s","databaseName":"FREEPDB1","encryption":"%s"}' "$1" "$2" "$oracle_password" "$3"
}

check "with CA: Oracle oracle.example.test, verify-full" ca 200 "" "$(oracle oracle.example.test 2484 verify-full)"
# Right after the line above, as for PostgreSQL: the pool must not hand its checked connection over for another name.
check "with CA: Oracle other-oracle.example.test, verify-full (wrong name)" ca 400 'isn'"'"'t for "other-oracle.example.test"' "$(oracle other-oracle.example.test 2484 verify-full)"
check "without CA: Oracle oracle.example.test, verify-full (unknown authority)" plain 400 "isn't from an authority" "$(oracle oracle.example.test 2484 verify-full)"
check "with CA: Oracle without TLS plain-oracle.example.test, verify-full" ca 400 "doesn't answer with TLS" "$(oracle plain-oracle.example.test 1521 verify-full)"
check "with CA: Oracle without TLS plain-oracle.example.test, require" ca 200 "" "$(oracle plain-oracle.example.test 1521 require)"

exit "$failed"

#!/bin/bash
# Checks the encryption options (plan 2.9) with real certificates and the real app image: the side the unit and API tests
# can't reach, because they would need a certificate authority in the machine's trust store. A made-up authority signs a
# PostgreSQL and a SQL Server certificate; one app container has that authority in /app/ca-certificates, the other has not.
#   bash tools/tls-check/check.sh <app image>        e.g.  bash tools/tls-check/check.sh mdbnavigator:local
# Prints one line per check ("ok" or "FAIL") and exits 1 if any failed. Needs Docker, openssl and curl; works in Git Bash.
# Everything it makes is named tls-check-<pid> and removed at the end. SQL Server needs about 2 GB of memory.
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
printf 'subjectAltName=DNS:db.example.test\nextendedKeyUsage=serverAuth\n' > srv.ext
openssl x509 -req -in srv.csr -CA ca.crt -CAkey ca.key -CAcreateserial -out srv.crt -days 3 -extfile srv.ext 2>/dev/null
# What goes into the servers: not the authority's key.
mkdir server
printf '[network]\ntlscert = /var/opt/mssql/tls/srv.crt\ntlskey = /var/opt/mssql/tls/srv.key\n# SqlClient\047s logins are dropped with 1.3.\ntlsprotocols = 1.2\n' > server/mssql.conf
cp srv.crt srv.key server/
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
    docker create --name "$run-app-$app" --network "$run" -p 127.0.0.1::8080 \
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

exit "$failed"

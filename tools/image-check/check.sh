#!/usr/bin/env bash
# Starts an app image the way the README tells people to, and checks that they can sign in. See README.md.
#   bash tools/image-check/check.sh <app image>
set -euo pipefail
# Git Bash would turn /app into a Windows path.
export MSYS_NO_PATHCONV=1

image=${1:?Usage: check.sh <app image>}
name="image-check-$$"
email=you@example.com
password=change-this-password

cleanup() {
    docker rm -f "$name" >/dev/null 2>&1 || true
    docker volume rm "$name" >/dev/null 2>&1 || true
}
trap cleanup EXIT

fail() {
    echo "FAIL  $1"
    docker logs "$name" 2>&1 | tail -40 || true
    exit 1
}

# The README's command, but for the names, the port (a free one that Docker picks) and --restart.
start() {
    docker run -d --name "$name" -p 127.0.0.1::8080 -v "$name:/app/data" \
        -e Auth__SignUp=Closed -e Auth__Admin__Email=$email -e Auth__Admin__Password=$password "$image" >/dev/null
    # A container that has stopped already has no port.
    port=$(docker port "$name" 8080/tcp 2>/dev/null | head -1) || true
    [ -n "$port" ] || fail "the container stopped at once"
    url="http://$port"
}

wait_until_healthy() {
    for _ in $(seq 1 60); do
        [ "$(curl -fsS -m 5 "$url/health" 2>/dev/null || true)" = Healthy ] && return 0
        sleep 1
    done
    return 1
}

sign_in() {
    curl -s -m 15 -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
        -d "{\"email\":\"$email\",\"password\":\"$1\"}" "$url/api/auth/login?useCookies=true" || true
}

start
wait_until_healthy || fail "not healthy within 60 seconds"
echo "ok    healthy"

page=$(curl -s -m 15 -o /dev/null -w '%{http_code} %{content_type}' "$url/" || true)
case "$page" in "200 text/html"*) echo "ok    serves the UI" ;; *) fail "the UI answered: $page" ;; esac

# The wrong password too, or an app that lets everybody in would pass.
[ "$(sign_in not-the-password)" = 401 ] || fail "a wrong password isn't refused"
answer=$(sign_in "$password")
[ "$answer" = 200 ] || fail "signing in answered $answer"
echo "ok    signs in with the command's email and password"

[ "$(docker exec "$name" id -u)" != 0 ] || fail "runs as root"
echo "ok    doesn't run as root"

docker exec "$name" sh -c 'test -s /app/LICENSE && test -s /app/THIRD-PARTY-NOTICES.txt' || fail "the licences are missing"
echo "ok    has the licences"

# As an update does: another container, the same volume.
docker rm -f "$name" >/dev/null
start
wait_until_healthy || fail "not healthy on an existing volume"
answer=$(sign_in "$password")
[ "$answer" = 200 ] || fail "signing in on an existing volume answered $answer"
echo "ok    keeps its data in the volume"

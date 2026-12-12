#!/bin/sh
# Emails the owner when the demo's rebuild failed (docs/hosting.md, section 9). systemd starts it through
# mdbnavigator-update-failed.service, which mdbnavigator-update.service names in OnFailure=. Without it a failed
# rebuild goes unnoticed: the old containers keep running, so the uptime monitor stays green while the demo stops
# getting security fixes.
#   sh deploy/notify-failure.sh --test    sends a test email, to check the setup
# It sends through the SMTP account the app uses (MDBNAV_SMTP_* and MDBNAV_EMAIL_FROM in .env) to
# MDBNAV_DEMO_OWNER_EMAIL, with curl: the server needs no mail program and no other account.
set -eu
cd "$(dirname "$0")/.."

# Another file only in test runs.
env_file=${MDBNAV_ENV_FILE:-.env}
unit=${MONITOR_UNIT:-mdbnavigator-update.service}

fail() {
    echo "notify-failure: $1" >&2
    exit 1
}

# One value from .env, as Docker Compose reads a plain KEY=value line: the last one wins, and quotes around the
# value are dropped. The file is not run as a script: it isn't written for a shell (a value may hold spaces or $).
env_value() {
    sed -n "s/^$1=//p" "$env_file" | tail -n 1 | tr -d '\r' | sed -e 's/^"\(.*\)"$/\1/' -e "s/^'\(.*\)'\$/\1/"
}

required() {
    value=$(env_value "$1")
    [ -n "$value" ] || fail "$1 is not set in $env_file"
    printf '%s' "$value"
}

command -v curl >/dev/null 2>&1 || fail "curl is not installed"
[ -r "$env_file" ] || fail "cannot read $env_file"

to=$(required MDBNAV_DEMO_OWNER_EMAIL)
from=$(required MDBNAV_EMAIL_FROM)
user=$(required MDBNAV_SMTP_USERNAME)
password=$(required MDBNAV_SMTP_PASSWORD)
domain=$(required MDBNAV_DOMAIN)
# The same defaults as compose.demo.yaml.
host=$(env_value MDBNAV_SMTP_HOST)
host=${host:-smtp-relay.brevo.com}
port=$(env_value MDBNAV_SMTP_PORT)
port=${port:-587}

# Port 465 speaks TLS from the first byte. Every other port starts plain and has to switch to TLS (--ssl-reqd
# below), so the password never travels unencrypted.
if [ "$port" = 465 ]; then
    url="smtps://$host:$port"
else
    url="smtp://$host:$port"
fi
# The sender's domain names this machine to the mail server and in the Message-ID, not the server's own name.
mail_domain=${from##*@}

if [ "${1:-}" = "--test" ]; then
    test_run=yes
    subject="MDBNavigator demo: test of the rebuild failure notice ($domain)"
    lines=5
else
    test_run=no
    subject="MDBNavigator demo: the rebuild failed ($domain)"
    lines=40
fi

# The failed run's own output: systemd names the run in MONITOR_INVOCATION_ID. Without it (a run by hand) the
# unit's latest lines. Only plain characters and lines of a length every mail server takes.
if [ -n "${MONITOR_INVOCATION_ID:-}" ]; then
    set -- "_SYSTEMD_INVOCATION_ID=$MONITOR_INVOCATION_ID"
else
    set -- -u "$unit"
fi
log=$(journalctl "$@" -n "$lines" -o cat --no-pager 2>/dev/null | LC_ALL=C tr -cd '\11\12\40-\176' | cut -c1-500) || true
[ -n "$log" ] || log="(no output found)"

umask 077
message=$(mktemp)
trap 'rm -f "$message"' EXIT
{
    echo "From: MDBNavigator demo <$from>"
    echo "To: <$to>"
    echo "Subject: $subject"
    echo "Date: $(LC_ALL=C date -R)"
    echo "Message-ID: <$(date +%s).$$.rebuild@$mail_domain>"
    echo "MIME-Version: 1.0"
    echo "Content-Type: text/plain; charset=us-ascii"
    echo
    if [ "$test_run" = yes ]; then
        echo "This is a test: nothing failed. If the rebuild of the MDBNavigator demo at"
        echo "$domain ever fails, an email like this one tells you."
        echo
        echo "The last lines of the latest run, to show that they can be read:"
    else
        echo "The rebuild of the MDBNavigator demo at $domain failed."
        echo
        echo "When:    $(date -u '+%Y-%m-%d %H:%M') UTC"
        echo "Result:  ${MONITOR_SERVICE_RESULT:-unknown} (status ${MONITOR_EXIT_STATUS:-unknown})"
        echo
        echo "The demo keeps running on its previous images, but it gets no new base"
        echo "images (security fixes) until a rebuild succeeds. The usual causes and what"
        echo "to do: docs/hosting.md, section 12, \"The rebuild failed\"."
        echo
        echo "The last lines of the run:"
    fi
    echo
    printf '%s\n' "$log"
    echo
    echo "The whole run, on the server: journalctl -u $unit"
} > "$message"

# The password reaches curl on its standard input, not as an argument: arguments show in the process list, which
# every user of the machine can read.
escaped=$(printf '%s' "$user:$password" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g')
curl --silent --show-error --connect-timeout 20 --max-time 60 --ssl-reqd --crlf \
    --url "$url/$mail_domain" --mail-from "$from" --mail-rcpt "$to" --upload-file "$message" \
    --config - <<EOF || fail "the email could not be sent"
user = "$escaped"
EOF
# No address here: the logs hold no emails.
echo "notify-failure: sent to MDBNAV_DEMO_OWNER_EMAIL"

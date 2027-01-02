# Hosting the public demo

How the demo at `demo.mdbnavigator.com` is run: one small server, Docker Compose with `compose.demo.yaml` (the app, the sample databases and Caddy in front for HTTPS), DNS at Cloudflare, and email sent through Brevo. The root, `mdbnavigator.com` (with `www.`), is not on this server: it is the project's [website](#16-the-website), static pages on GitHub Pages.

Anyone can run their own the same way with their own domain: replace `<domain>` everywhere below with the domain itself (e.g. `mdbnavigator.com`). The demo then runs at `demo.<domain>`; the emails come from `support@<domain>`.

What the setup protects and why: [security.md, Public demo](security.md#public-demo).

Never put real addresses, emails or secrets into this file.

## Contents

1. [What you need](#1-what-you-need)
2. [The server](#2-the-server)
3. [DNS at Cloudflare](#3-dns-at-cloudflare)
4. [Mail records](#4-mail-records)
5. [First login and the basics](#5-first-login-and-the-basics)
6. [Docker and automatic updates](#6-docker-and-automatic-updates)
7. [The app](#7-the-app)
8. [Checks](#8-checks)
9. [The weekly rebuild](#9-the-weekly-rebuild)
10. [Uptime monitor](#10-uptime-monitor)
11. [Day to day](#11-day-to-day)
12. [When something is wrong](#12-when-something-is-wrong)
13. [MS SQL Server](#13-ms-sql-server)
14. [MariaDB](#14-mariadb)
15. [FerretDB](#15-ferretdb)
16. [The website](#16-the-website)

## 1. What you need

- Accounts at **Hetzner Cloud** (the server), **Cloudflare** (the domain's DNS), **Brevo** (sending email, with the domain authenticated) and **UptimeRobot** (the uptime monitor).
- A **password manager**, for the server's `.env`, the `mdbnav` user's password and the admin password.
- An **SSH key**. On Windows, in PowerShell:

```sh
ssh-keygen -t ed25519 -C "mdbnavigator-server"
```

The public half is `~\.ssh\id_ed25519.pub`; that is the one you give Hetzner.

## 2. The server

A new Hetzner account may be asked to verify itself before it can create anything ("increased level of risk"): by card, which in 2026 took a €25 prepayment that became account credit (it shows on the balance about a day later), or by an ID document, checked by hand. Create a project (`mdbnavigator`) and switch on 2FA for the account.

**First the firewall** (Hetzner Console → Firewalls → Create Firewall), named `mdbnavigator`:

| Direction | Protocol | Port |
|---|---|---|
| Inbound | TCP | 22 |
| Inbound | TCP | 80 |
| Inbound | TCP | 443 |
| Inbound | UDP | 443 |
| Inbound | ICMP | |

Outbound stays open. The firewall is the provider's, not `ufw` on the server: Docker's published ports bypass `ufw`, and a firewall outside the server can't be switched off from inside it.

**Then the server** (Hetzner Console → Servers → Add Server):

- Location: one in the EU.
- Image: Ubuntu 24.04 or 26.04 (both LTS; Docker has packages for both, checked 2026-11-21). The demo's server runs 26.04.
- Type: Shared Resources → **Cost-Optimized**, x86, **CX23** (2 vCPU, 4 GB; €7.19 a month with its IPv4 address, VAT included, in 2026). Hetzner preselects Regular Performance, whose 2 vCPU / 4 GB type costs about three times as much. Cost-Optimized has "limited availability": if CX23 is greyed out in one EU location, try another.
- Networking: public IPv4 and IPv6 both on. IPv6 costs nothing; it just gets no DNS record (section 3).
- SSH key: the one from section 1.
- Firewall: `mdbnavigator`.
- Backups: **off**. The visitor list must be gone 90 days after the last visit, as the demo terms promise, and a backup would keep it longer.
- Name: `mdbnavigator`.

Note the server's IPv4 address.

## 3. DNS at Cloudflare

Do this now: the records need a few minutes before the first start, and Caddy can't get a certificate without them.

Cloudflare → the domain → DNS → Records. **Every record "DNS only" (grey cloud).** Cloudflare suggests "Proxied" for new records; switch it off.

| Type | Name | Content | Proxy |
|---|---|---|---|
| A | `demo` | the server's IPv4 address | DNS only |
| A | `@` | four records: `185.199.108.153`, `185.199.109.153`, `185.199.110.153`, `185.199.111.153` | DNS only |
| AAAA | `@` | four records: `2606:50c0:8000::153`, `2606:50c0:8001::153`, `2606:50c0:8002::153`, `2606:50c0:8003::153` | DNS only |
| CNAME | `www` | `kalliman.github.io` | DNS only |

`demo` is the demo itself; `@` (the domain) and `www` are the project's website on GitHub Pages (section 16). A subdomain costs nothing: it is just a record. With only a demo, leave `@` and `www` out, or point them at the server (an A record with its address for `@`, a CNAME to `<domain>` for `www`) and name them in `MDBNAV_REDIRECT_DOMAINS` (section 7).

No `AAAA` records for names that lead to the server: Docker hands IPv6 connections to a container from an address of its own, so every IPv6 visitor would share one address and its limits.

DNS → Settings → **DNSSEC: Enable**.

Check from your own machine; `demo` gives the server's address, the other two GitHub's (or the server's, when you pointed them there):

```sh
nslookup demo.<domain> 1.1.1.1
nslookup <domain> 1.1.1.1
nslookup www.<domain> 1.1.1.1
```

## 4. Mail records

- **Cloudflare Email Routing** (Email Service → Email Routing → Onboard Domain → `<domain>`) forwards `support@<domain>` to your own inbox. Accept the records it adds: three MX, SPF (`TXT @ "v=spf1 include:_spf.mx.cloudflare.net ~all"`) and DKIM (`cf2024-1._domainkey`); leave them as they are. Then Routing rules → Create routing rule: custom address `support`, action Send to an email, your own inbox, and confirm that inbox from the email Cloudflare sends. Leave Catch-all disabled: it would forward spam sent to any guessed address. Test by sending to `support@<domain>` from another mailbox.
- **Brevo:** Senders, Domains & Dedicated IPs → Domains → Add a domain → `<domain>`.
  - **Branded subdomain:** leave it empty. It only makes Brevo's click-tracking links look like your domain; the sign-in links must not be tracked at all.
  - **Setup method: Manual.** "Automatic" gives Brevo write access to the domain's DNS and may add a second SPF record.
  - Add exactly the records Brevo shows (in 2026: a `brevo-code` TXT on `@`, CNAMEs `brevo1._domainkey` and `brevo2._domainkey`, and a `_dmarc` TXT), with these rules:
    - Every CNAME **DNS only**: Cloudflare proxies new CNAMEs by default, and a proxied DKIM CNAME breaks DKIM. Ignore Cloudflare's banner that asks for proxying.
    - **Never a second SPF record.** Brevo asked for none in 2026 (its mail passes DMARC through DKIM). If it does ask for an SPF include, add it to the existing record: `v=spf1 include:_spf.mx.cloudflare.net include:<Brevo's> ~all`.
    - DMARC: Brevo's value, `v=DMARC1; p=none; rua=mailto:rua@dmarc.brevo.com`. `rua` sends Brevo the daily reports of mail sent as the domain (counts and sending servers, nothing about visitors), which Brevo shows you.

  Press Verify records in Brevo until every record is green, then Authenticate domain. Then Senders → Add a sender: `MDBNavigator`, `support@<domain>` (its confirmation code arrives through the forwarding).
- An **SMTP key:** Brevo → SMTP & API → SMTP → Generate a new SMTP key. The login shown there is `MDBNAV_SMTP_USERNAME`, the key is `MDBNAV_SMTP_PASSWORD`. **The key expires after a year** (the table shows "Expires on"): put a reminder in your calendar a few weeks before, or the sign-in emails stop (section 11).

DMARC is tightened in section 8, after a test email shows it passing.

## 5. First login and the basics

As root, once:

```sh
ssh root@<server address>
apt update && apt full-upgrade -y
adduser mdbnav                       # asks for a password: it's for sudo; keep it in the password manager
usermod -aG sudo mdbnav
install -d -m 700 -o mdbnav -g mdbnav /home/mdbnav/.ssh
install -m 600 -o mdbnav -g mdbnav /root/.ssh/authorized_keys /home/mdbnav/.ssh/authorized_keys
reboot
```

Then, in a **new** terminal, `ssh mdbnav@<server address>` must work before you go on. Lock SSH down (keys only, no root):

```sh
sudo tee /etc/ssh/sshd_config.d/10-mdbnavigator.conf >/dev/null <<'EOF'
PermitRootLogin no
PasswordAuthentication no
KbdInteractiveAuthentication no
EOF
sudo sshd -t && sudo systemctl restart ssh
sudo sshd -T | grep -Ei '^(permitrootlogin|passwordauthentication|kbdinteractiveauthentication) '
```

The last command prints all three as `no`. Keep this terminal open until `ssh mdbnav@<server address>` still works from another one. The `10-` prefix matters: the first value sshd reads wins, and Ubuntu's cloud image may ship a `50-cloud-init.conf` that allows passwords.

Swap, for the builds (the UI build alone may use up to 4 GB):

```sh
sudo fallocate -l 4G /swapfile && sudo chmod 600 /swapfile && sudo mkswap /swapfile && sudo swapon /swapfile
echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab
free -h        # Swap: 4.0Gi
timedatectl    # Time zone: Etc/UTC
```

## 6. Docker and automatic updates

Install Docker Engine from Docker's apt repository, as https://docs.docker.com/engine/install/ubuntu/ describes ("Install using the apt repository"; packages `docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin`). Then:

```sh
sudo usermod -aG docker mdbnav
```

Sign out and in again; `docker run --rm hello-world` now works without sudo. The `docker` group is as powerful as root, which is fine here: `mdbnav` is the only user.

The demo needs Docker Compose 2.24.4 or later: `docker compose version`. With an older one Compose refuses `compose.demo.yaml`, and the weekly rebuild fails while the running demo stays as it is.

**Automatic updates.** Ubuntu's own security updates are on by default; this adds Docker's packages (the engine is what keeps the containers apart) and a reboot when an update needs one:

```sh
cat /etc/apt/apt.conf.d/20auto-upgrades     # both lines end in "1"; if the file is missing: sudo dpkg-reconfigure -plow unattended-upgrades
apt-cache policy docker-ce | grep -m1 'o=Docker'   # shows o=Docker,...,l=Docker CE
sudo tee /etc/apt/apt.conf.d/52mdbnavigator >/dev/null <<'EOF'
// Docker's packages too: the engine is what keeps the containers apart.
Unattended-Upgrade::Origins-Pattern {
        "origin=Docker,label=Docker CE";
};
// Reboot for a new kernel at 04:30 UTC; the containers start again by themselves.
Unattended-Upgrade::Automatic-Reboot "true";
Unattended-Upgrade::Automatic-Reboot-Time "04:30";
EOF
sudo unattended-upgrade --dry-run --debug 2>&1 | grep -i 'allowed origins'   # lists origin=Docker,label=Docker CE
```

If `apt-cache policy` shows other `o=` or `l=` values than `Docker` and `Docker CE`, use those in the file.

## 7. The app

```sh
sudo install -d -o mdbnav -g mdbnav /opt/mdbnavigator
git clone https://github.com/KalliMan/MDBNavigator.git /opt/mdbnavigator
cd /opt/mdbnavigator
cp .env.example .env && chmod 600 .env
openssl rand -hex 16       # run once per invite code and for the demo_reader password
openssl rand -base64 24    # the admin password
nano .env
```

The repository is cloned over HTTPS, so the server holds no GitHub credentials. What goes into `.env`:

| Setting | Value |
|---|---|
| `COMPOSE_FILE` | `docker-compose.yml:compose.demo.yaml` (uncomment it): plain `docker compose ...` commands then always use the demo setup |
| `MDBNAV_ADMIN_EMAIL`, `MDBNAV_ADMIN_PASSWORD` | your email; the random password (the admin can sign in on the public site) |
| `MDBNAV_DEMO_READER_PASSWORD` | random (`openssl rand -hex 24`), used nowhere else; only letters, digits and `+ / = . _ -` |
| `MDBNAV_PASSWORD_KEY` | empty (no remembered passwords on an instance strangers use) |
| `MDBNAV_DEMO_CODE_LINKEDIN`, `MDBNAV_DEMO_CODE_CV`, `MDBNAV_DEMO_CODE_FRIENDS`, `MDBNAV_DEMO_CODE_GITHUB` | random, one each (the GitHub one goes into the README's demo link, so it is public) |
| `MDBNAV_DEMO_CODE_WEBSITE` | random; opens the demo to everyone who finds the start page. Leave it blank for a demo by invitation only |
| `MDBNAV_DEMO_OWNER_EMAIL` | your own inbox (new visitors, and a failed weekly rebuild) |
| `MDBNAV_DEMO_CONTACT_EMAIL` | `support@<domain>` |
| `MDBNAV_DOMAIN` | `demo.<domain>` |
| `MDBNAV_REDIRECT_DOMAINS` | names that redirect to the demo, separated by spaces. Without any: `http://www.demo.<domain>`. Caddy needs a name there, and with `http://` it asks for no certificate |
| `MDBNAV_EMAIL_FROM` | `support@<domain>` |
| `MDBNAV_SMTP_USERNAME`, `MDBNAV_SMTP_PASSWORD` | Brevo's SMTP login and key |
| `MDBNAV_AI_CLOUDFLARE_URL`, `MDBNAV_AI_CLOUDFLARE_TOKEN` | optional, the AI assistant: `https://api.cloudflare.com/client/v4/accounts/<account id>/ai/v1`, and a Workers AI token (Read and Edit) made for this server only, limited to its IP address if you like, so it can be revoked without touching your local one |
| `MDBNAV_AI_GROQ_URL`, `MDBNAV_AI_GROQ_KEY` | optional, the assistant's fallback: `https://api.groq.com/openai/v1` and a Groq API key. With all four blank the assistant is off |
| `COMPOSE_PROFILES` | optional, more sample databases: `mssql`, `mariadb`, `ferretdb`, or several with commas and no spaces: `mssql,mariadb,ferretdb`. See sections 13 to 15. `oracle` starts nothing here: an Oracle server needs about 3 GB of memory, so the demo has none, and its app is built without Oracle's driver |
| `MDBNAV_DEMO_MSSQL_SA_PASSWORD` | needed with `mssql`: a random password (`openssl rand -base64 24`) |
| `MDBNAV_DEMO_FERRETDB_PASSWORD` | with `ferretdb`: a random password (`openssl rand -base64 24`) for the read-only user there, used nowhere else; only letters, digits and `+ / = . _ -`. Left out, it is `MDBNAV_DEMO_READER_PASSWORD` |

Copy the finished `.env` into the password manager. Then, once the `nslookup` checks of section 3 pass:

```sh
docker compose up -d --build     # the first build takes a while on two vCPUs; the sample data loads after it
docker compose logs -f caddy     # wait for "certificate obtained successfully" for demo.<domain> (and each redirect name without http://); Ctrl+C
docker compose ps                # app, sample-db and caddy are up
```

## 8. Checks

From your own machine:

| Command | Shows |
|---|---|
| `curl -sI https://demo.<domain>/` | `HTTP/2 200`, `strict-transport-security: max-age=31536000`, `content-security-policy`, no `server` or `via` line |
| `curl -sI http://demo.<domain>/` | `308`, `location: https://demo.<domain>/` |
| `curl -sI "https://<domain>/?code=x"` | `301`, `location: https://demo.<domain>/?code=x`, `cache-control: max-age=86400` |
| `curl -sI https://www.<domain>/x` | `301`, `location: https://demo.<domain>/x`, `cache-control: max-age=86400` |
| `curl -s https://demo.<domain>/health` | `Healthy` |
| `curl -m 5 http://<server address>:8080/` | times out (the app's own port is not reachable from outside) |
| `ssh root@<server address>` | `Permission denied (publickey)` |

The two `301` rows apply only with redirect names (`MDBNAV_REDIRECT_DOMAINS`, section 7).

The `strict-transport-security` line also proves the app trusts Caddy: the app sends it only when it believes the request came over HTTPS.

Then in the browser:

1. Open `https://demo.<domain>/?code=<the Friends code>`, press "Try the demo" and give your own email.
2. The email arrives in the inbox, not in spam. In Gmail, "Show original" shows `SPF: PASS`, `DKIM: PASS with domain <domain>` and `DMARC: PASS`.
3. Start the session. `select * from demo.measurements` streams rows (DevTools → Network: `batchCommandResult` with status `101`, a WebSocket).
4. End the demo.

Now tighten DMARC: Cloudflare → the `_dmarc` TXT record → change only `p=none` to `p=quarantine`, keeping the rest (`v=DMARC1; p=quarantine; rua=mailto:rua@dmarc.brevo.com`).

Also check the link in that email: it must point straight to `https://demo.<domain>/...`. If it goes through a Brevo address, switch off click tracking in Brevo's transactional settings: a tracked sign-in link passes through Brevo's servers.

Optional: https://www.ssllabs.com/ssltest/ with "Do not show the results on the boards" ticked gives grade A.

## 9. The weekly rebuild

```sh
sudo cp /opt/mdbnavigator/deploy/mdbnavigator-update.service /opt/mdbnavigator/deploy/mdbnavigator-update-failed.service /opt/mdbnavigator/deploy/mdbnavigator-update.timer /etc/systemd/system/
sudo systemd-analyze verify /etc/systemd/system/mdbnavigator-update.service /etc/systemd/system/mdbnavigator-update-failed.service
sudo systemctl daemon-reload
sudo systemctl enable --now mdbnavigator-update.timer
systemctl list-timers mdbnavigator-update.timer        # NEXT: the coming Sunday 03:30 UTC
sudo systemctl start mdbnavigator-update.service       # once now, to see it work; takes minutes
journalctl -u mdbnavigator-update -n 30 --no-pager     # ends without errors
sh /opt/mdbnavigator/deploy/notify-failure.sh --test   # a test email arrives at MDBNAV_DEMO_OWNER_EMAIL
```

Every Sunday at 03:30 UTC, `deploy/update.sh` pulls Caddy's latest 2.11 release, rebuilds the app and the sample databases on fresh base images (.NET, Node, PostgreSQL 17, SQL Server 2022, MariaDB 11.8), restarts only what changed, and removes old images and build cache. FerretDB and DocumentDB stay at the versions in the repository: FerretDB has had no release since November 2025. The PostgreSQL under them is built again in full every time, so it gets PostgreSQL 17's minor releases and Debian's fixes as packages; that restarts the FerretDB sample once a week.

- It **never runs `git pull`**: new code goes live only when you pull it yourself (section 11).
- A failed build leaves the running containers as they were, **and you get an email** with the last lines of the run (`deploy/notify-failure.sh`, sent through the app's SMTP account to `MDBNAV_DEMO_OWNER_EMAIL`). Nothing else would show it: the old containers still answer, so the uptime monitor stays green while the security fixes stop arriving. What to do then: section 12.
- `sh deploy/update.sh` run by hand sends no email: you see its output.
- A guest in a session at that moment loses it.
- With MS SQL Server on, it is stopped while the images are built (the build needs its memory) and started again afterwards, also after a failed build. Guests have only the other samples meanwhile. The run ends only when SQL Server, MariaDB and FerretDB, if they are on, are ready; if they aren't within 15 minutes, you get the email.
- If something stays down, the uptime monitor (section 10) tells you.

## 10. Uptime monitor

UptimeRobot → New monitor: type HTTP(s), URL `https://demo.<domain>/health`, every 5 minutes, alerts by email.

`/health` answers 503 when the app's database doesn't answer, and an expired or broken certificate fails the check too.

## 11. Day to day

In `/opt/mdbnavigator`:

| Task | How |
|---|---|
| Put new code live | `git pull --ff-only && sh deploy/update.sh` |
| Change a setting, rotate or blank an invite code | edit `.env`, then `docker compose up -d` (and update the password manager's copy) |
| Logs | `docker compose logs --since 1h app` (or `sample-db`, `caddy`) |
| Visitors per day | sign in as the admin: the account page has "Demo visits" |
| Restart | `docker compose restart app` |
| After a reboot | nothing: the containers start by themselves |
| Start over | `docker compose down -v` deletes the visitor list, the admin account and the certificates; mind Let's Encrypt's limit of 5 identical certificates a week |
| Packages (NuGet, npm) | updated in the repository, then "Put new code live" |
| Brevo's SMTP key expires (yearly) | generate a new one (section 4), put it in `.env` as `MDBNAV_SMTP_PASSWORD`, `docker compose up -d`, then delete the old key in Brevo; `sh deploy/notify-failure.sh --test` shows that the failed-rebuild notice still gets through |

## 12. When something is wrong

- **No certificate:** `docker compose logs caddy`. Usually DNS (section 3: every name in `MDBNAV_DOMAIN` and `MDBNAV_REDIRECT_DOMAINS` points at this server, DNS only) or the firewall (ports 80 and 443). Don't restart again and again: Let's Encrypt allows 5 failed validations per hostname per hour.
- **Every visitor seems to share one address, or `strict-transport-security` is missing:** the app's log must have the line "Forwarded headers are trusted from loopback and 1 configured networks: 172.30.254.0/24" (`docker compose logs app | grep Forwarded`). `ReverseProxy__TrustedNetworks__0` and `proxy-net` must use the same `MDBNAV_PROXY_SUBNET`.
- **Emails don't arrive:** `docker compose logs app | grep -i smtp`, and Brevo → Transactional → Logs.
- **One visitor gets no more links:** Brevo adds a one-click "unsubscribe" to every email, sign-in links included (it can't be switched off below its Enterprise plan, and Gmail and Yahoo expect it). A visitor who used it, or whose mailbox reported the email as spam, is on Brevo's transactional blocklist for that sender: Brevo → the visitor's address in Transactional → Logs shows it; Contacts → Blocklisted contacts (or Transactional → Settings, depending on Brevo's menus) unblocks it. Do that only when the visitor asks.
- **The rebuild failed (an email says so):** the demo keeps running on the old images meanwhile. The email has the last lines; `journalctl -u mdbnavigator-update -n 100 --no-pager` shows more. `error NU1901` to `NU1904`: a NuGet package has a new security advisory, and the Release build refuses it. Update the version in `Directory.Packages.props`, push, then "Put new code live" (section 11). A download or registry that didn't answer: run `sh deploy/update.sh` by hand, or wait for next Sunday. `no space left on device`: `df -h /`, then `docker system prune`.
- **No email after a failed rebuild:** `journalctl -u mdbnavigator-update-failed -n 20 --no-pager` shows why (a setting missing from `.env`, or the mail server's answer). `sh deploy/notify-failure.sh --test` tries again.
- **The build is killed (out of memory):** `free -h` must show the swap (section 5).
- **MS SQL Server, MariaDB or FerretDB isn't there or not healthy:** section 13, 14 or 15.

## 13. MS SQL Server

Optional: guests get a further connection, the Sakila sample on SQL Server 2022 Express. Express is free, also in production, but not open source: starting it accepts [Microsoft's licence terms](https://www.microsoft.com/content/dam/microsoft/usetm/documents/sql-server/sql-server-2022-developer-express-evaluation/retail-packaged/SQLServer2022_SQLServer2022DeveloperExpressEvaluation_English.pdf) (`ACCEPT_EULA` in `docker-compose.yml`). It takes up to 2 GB of memory and about 4 GB of disk (the image 2.2 GB, the data at most 1.5 GB). It fits on the CX23 next to the rest. What guests can and can't do there: [security.md](security.md#public-demo).

**Switch it on**, in `/opt/mdbnavigator`:

```sh
free -h && df -h /              # about 2.5 GB "available" and 10 GB free disk, and the swap of section 5
cp -p .env .env.before-mssql
printf '\nCOMPOSE_PROFILES=mssql\nMDBNAV_DEMO_MSSQL_SA_PASSWORD=%s\n' "$(openssl rand -base64 24)" >> .env
git pull --ff-only && sh deploy/update.sh    # ends when SQL Server has its data; the first time takes minutes
docker compose ps               # sample-db-mssql is "healthy"; a new guest session shows both connections
```

With another sample already on, there is a `COMPOSE_PROFILES` line: put `mssql` into it (`COMPOSE_PROFILES=mssql,mariadb`) instead of adding a second one.

Copy the two new lines into the password manager's copy of `.env`, then `rm .env.before-mssql` (it holds the same secrets).

**Switch it off:** take `mssql` out of `COMPOSE_PROFILES` in `.env` (with nothing left in it, put a `#` in front of the line), then

```sh
docker compose rm -fs sample-db-mssql sample-db-mssql-load && docker compose up -d
```

The first command is needed: Compose doesn't stop a service whose profile is switched off. The data stays, so putting `mssql` back and `docker compose up -d` brings it back in seconds. To free its disk as well: `docker volume rm mdbnavigator_sample-db-mssql-data` and `docker image rm mdbnavigator-sample-db-mssql:local`.

| Task | How |
|---|---|
| Take its memory back for a moment | `docker compose stop sample-db-mssql`, later `docker compose start sample-db-mssql`. New guests see "Connection failed" for it and have the other samples. It also starts again when the server restarts; to leave it off, switch it off (above) |
| Logs | `docker compose logs sample-db-mssql` (the server), `docker compose logs sample-db-mssql-load` (loading the data) |
| What guests ran | `docker compose cp sample-db-mssql:/var/opt/mssql/log ./mssql-log`, then open its `demo_statements*.xel` files in SQL Server Management Studio; delete the copy afterwards |
| Start over, or after changing `MDBNAV_DEMO_READER_PASSWORD` | `docker compose rm -fs sample-db-mssql sample-db-mssql-load && docker volume rm mdbnavigator_sample-db-mssql-data && docker compose up -d`: loads the data again. `sa` is switched off and the password is set only while loading, so this is the only way to change anything in it |

When something is wrong:

- **`sample-db-mssql` restarts again and again:** its log says why. Usually `MDBNAV_DEMO_MSSQL_SA_PASSWORD` is missing or too weak.
- **It stays "health: starting" or "unhealthy":** the loader's log. `Login failed for user 'demo_reader'` means the reader's password changed after the load: start over (above). A load that was cut off starts again by itself at the next `docker compose up -d`.
- **The server is short of memory:** `docker stats --no-stream`. SQL Server keeps what it has taken (up to about 1.7 GB), which is normal. If the rest has too little, switch it off.

## 14. MariaDB

Optional: guests get a further connection, the Sakila sample on MariaDB 11.8. It may use 512 MB of memory (about 125 MB after the start) and needs up to 1.3 GB of disk: the image 465 MB, the data 270 MB, the statement log at most 60 MB, temporary data at most 512 MB. It needs no password of its own. What guests can and can't do there: [security.md](security.md#public-demo).

**Switch it on**, in `/opt/mdbnavigator`:

```sh
free -h && df -h /              # at least 1 GB "available" and 3 GB free disk
grep '^MDBNAV_DEMO_READER_PASSWORD=' .env | grep -cv '^[A-Za-z0-9+/=._-]*$'    # 0: MariaDB's loader accepts the password
nano .env                       # add mariadb to COMPOSE_PROFILES, e.g. COMPOSE_PROFILES=mssql,mariadb; one such line only
git pull --ff-only && sh deploy/update.sh    # ends when MariaDB has its data
docker compose ps               # sample-db-mariadb is "healthy"; a new guest session shows the connection
```

Then update the password manager's copy of `.env`.

**Switch it off:** take `mariadb` out of `COMPOSE_PROFILES`, then

```sh
docker compose rm -fs sample-db-mariadb && docker compose up -d
```

The first command is needed: Compose doesn't stop a service whose profile is switched off. The data stays. To free its disk as well: `docker volume rm mdbnavigator_sample-db-mariadb-data` and `docker image rm mdbnavigator-sample-db-mariadb:local`.

| Task | How |
|---|---|
| Logs | `docker compose logs sample-db-mariadb`. The root password in it opens nothing: root is locked |
| What guests ran | `docker compose cp sample-db-mariadb:/var/lib/mysql/demo_statements.log ./`, and the older `demo_statements.log.1` to `.5`; delete the copies afterwards. The health check's own statement is there once a minute |
| Start over, or after changing `MDBNAV_DEMO_READER_PASSWORD` | `docker compose rm -fs sample-db-mariadb && docker volume rm mdbnavigator_sample-db-mariadb-data && docker compose up -d`: loads the data again. Every account but the guests' is locked and the password is set only while loading, so this is the only way to change anything in it |

When something is wrong:

- **It stays "health: starting" or "unhealthy", or restarts again and again:** its log. A first start that was cut off leaves a volume that never gets ready: start over (above). `DEMO_READER_PASSWORD may contain only …`: change the password in `.env`, then start over; SQL Server's sample takes the new one only after a new load too (section 13).
- **It restarted by itself:** `docker inspect -f '{{.RestartCount}} {{.State.OOMKilled}}' mdbnavigator-sample-db-mariadb-1`. A query that uses up its 512 MB can do that; nothing is lost.

## 15. FerretDB

Optional: guests get a further connection, the Sakila sample as MongoDB documents, on FerretDB 2.7. FerretDB is an open-source server (Apache-2.0) that speaks MongoDB's protocol; the start page and the connection's name say that it is not MongoDB's own. It is two containers, FerretDB and the PostgreSQL it keeps its data in. Together they may use 768 MB of memory (about 170 MB after the start, 350 MB with its cache full) and need about 3.5 GB of disk: the images 2.9 GB (2.4 GB as downloaded, the rest the package updates on top), the data 620 MB. Its read-only user gets a password of its own, `MDBNAV_DEMO_FERRETDB_PASSWORD`: FerretDB holds that password itself, and should know none that signs in to SQL Server or MariaDB. Without the setting it is `MDBNAV_DEMO_READER_PASSWORD`, as for the other samples. What guests can and can't do there: [security.md](security.md#public-demo).

**On the CX23 (4 GB) with SQL Server and MariaDB on as well,** the limits of all containers together are more than the server has, and the swap of section 5 is what is left when all are busy at once. After the start there is room. Look at `free -h` a day later too, and leave one of the samples off when "available" stays under 300 MB.

**Switch it on**, in `/opt/mdbnavigator`:

```sh
free -h && df -h /              # at least 1 GB "available" and 5 GB free disk
printf '\nMDBNAV_DEMO_FERRETDB_PASSWORD=%s\n' "$(openssl rand -base64 24)" >> .env    # its own password, in characters the loader accepts
nano .env                       # add ferretdb to COMPOSE_PROFILES, e.g. COMPOSE_PROFILES=mssql,mariadb,ferretdb; one such line only
git pull --ff-only && sh deploy/update.sh    # ends when FerretDB has its data; the first time it also downloads 2.4 GB
docker compose ps               # both sample-db-ferretdb and sample-db-ferretdb-postgres are "healthy"; a new guest session shows the connection
```

Then update the password manager's copy of `.env`.

**Switch it off:** take `ferretdb` out of `COMPOSE_PROFILES`, then

```sh
docker compose rm -fs sample-db-ferretdb sample-db-ferretdb-postgres && docker compose up -d
```

The first command is needed: Compose doesn't stop a service whose profile is switched off. The data stays. To free its disk as well: `docker volume rm mdbnavigator_sample-db-ferretdb-data` and `docker image rm mdbnavigator-sample-db-ferretdb:local ghcr.io/ferretdb/ferretdb:2.7.0`.

| Task | How |
|---|---|
| Logs | `docker compose logs sample-db-ferretdb` (FerretDB), `docker compose logs sample-db-ferretdb-postgres` (its PostgreSQL, the load, and every command of the guests) |
| What guests ran | The commands stand in PostgreSQL's log as bytes. Below: they are turned into text again |
| Start over, or after setting or changing `MDBNAV_DEMO_FERRETDB_PASSWORD` (`MDBNAV_DEMO_READER_PASSWORD`, while it has none of its own) | `docker compose rm -fs sample-db-ferretdb sample-db-ferretdb-postgres && docker volume rm mdbnavigator_sample-db-ferretdb-data && docker compose up -d`: loads the data again. The password is set only while loading, and nobody can sign in who could change it, so this is the only way to change anything in it |

The commands guests ran, oldest first and each once, as long as the log has them (five files of 10 MB):

```sh
{ echo 'set documentdb_core.bsonUseEJson = on;'
  docker compose logs sample-db-ferretdb-postgres | grep -oE "'.x[0-9a-f]+'" | awk '!seen[$0]++' \
    | sed 's/.*/select documentdb_core.bson_from_bytea(&);/'
} | docker compose exec -T sample-db-ferretdb-postgres psql -U sample -d postgres -X -At
```

A line reads `{ "find" : "films", "filter" : { … }, … "$db" : "sakila" }`. A command longer than 16 KB is cut in the log and can't be turned back, so it is left out here; its line in the log ends with `...'`.

When something is wrong:

- **It stays "health: starting" or "unhealthy", or restarts again and again:** the log of `sample-db-ferretdb-postgres`. A first start that was cut off leaves a volume that never gets ready: start over (above). `DEMO_READER_PASSWORD may contain only …`: change the password in `.env`, then start over; the other samples take the new one only after a new load too (sections 13 and 14).
- **`password authentication failed for user "demo_reader"` in either log:** the password in `.env` is newer than the data. Start over.
- **It restarted by itself:** `docker inspect -f '{{.Name}} {{.RestartCount}} {{.State.OOMKilled}}' $(docker compose ps -aq sample-db-ferretdb sample-db-ferretdb-postgres)`. Nothing is lost.
- **It answers slowly:** a guest's stopped commands work on for up to 30 seconds each ([security.md](security.md#public-demo)). `docker stats --no-stream` shows it.

## 16. The website

`https://mdbnavigator.com/` is made of the static pages in `website/`, hosted by GitHub Pages: nothing of it runs on the server, and it stays up when the demo is down. `.github/workflows/website.yml` builds, checks and publishes it on every push to `master` that changes it (or by hand: Actions → Website → Run workflow).

Set up once, in this order, so that the website is live before the demo changes:

1. **Keep the domain yours:** github.com → your profile's Settings → Pages → Add a domain → `<domain>`. Add the TXT record it shows (`_github-pages-challenge-<account>`) at Cloudflare, then Verify. Leave the record there for good: it stops others from using the domain on their own Pages.
2. Repository → Settings → Pages → Source: **GitHub Actions**. Then run the workflow.
3. When it is green: Settings → Pages → Custom domain → `<domain>` → Save. The DNS check fails until the next step. There is no `CNAME` file: with a workflow GitHub ignores it.
4. Cloudflare → DNS: the `@` and `www` records of section 3. **Leave the MX and TXT records:** they carry the mail.
5. Wait for the certificate, then tick **Enforce HTTPS**. GitHub says up to 24 hours; until then `https://<domain>` shows a certificate warning. The demo is not affected.
6. On the server, in `.env`: `MDBNAV_REDIRECT_DOMAINS=http://www.demo.<domain>`, then `git pull --ff-only && sh deploy/update.sh`.

**Way back:** put the old A and CNAME records back, remove the AAAA records, and restore the old line in `.env`.

The website's "Try the demo" buttons lead to `https://demo.<domain>/demo`, which needs the public code (`MDBNAV_DEMO_CODE_WEBSITE`). **If you switch that code off,** `/demo` says that the demo is by invitation: change the website's buttons too (`website/src/`).

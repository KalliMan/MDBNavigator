# Authentication

How signing in works in MDBNavigator. This covers roadmap steps 0.1a–0.1e. Connection guardrails and other limits are 0.2.

## Goals

- A public or shared instance can't be used by anyone who isn't signed in.
- One person running it on their own machine doesn't need an account at all.
- A company hosting it for a team decides who gets an account.
- Database connections and running queries belong to one user and one browser tab, and nobody else can see them.

## Approach

ASP.NET Core Identity with its built-in API endpoints, accounts stored in the app's own SQLite database, and an HttpOnly session cookie. The browser talks to a single origin: in production the API serves the UI, and in development the Vite dev server proxies `/api` and `/batchCommandResult` to the API. No tokens are kept in JavaScript.

Identity's database storage uses EF Core, but only for the app's own data. Browsing user databases stays on Dapper.

## Storage

The app database is a single SQLite file, `data/mdbnavigator.db` under the app's folder by default. It needs no database server, and it also holds the app's other per-user data: saved connections (roadmap 1.2), later preferences, saved queries and history. It runs in WAL mode.

- **The file must be on a persistent local disk.** In Docker, the `data` folder is a mounted volume; without one, the data is lost when the container is recreated. Network file shares (SMB, NFS) are not safe for SQLite.
- **Protect the file like a secret.** It holds password hashes and the Data Protection keys, which are stored unencrypted: anyone with the file could forge sign-in cookies. Encrypting the keys (with a certificate) is a later option.
- **Backups** use SQLite's own copy (`VACUUM INTO 'backup.db'`) or a short app stop, never a plain file copy while the app is writing.
- **One app instance** per database file.
- **A database server later:** the code uses EF Core only, with no SQLite-specific SQL outside startup. Ids are GUIDs, times are UTC, and table names are snake_case. Migrations live in a per-database folder (`Migrations/Sqlite`). Adding PostgreSQL means adding a second migrations set and a setting to choose it.

## Settings

| Setting | Values | Meaning |
|---|---|---|
| `Auth:Mode` | `Accounts` (default), `None` | `None`: no sign-in, and the API accepts requests only from the local machine. |
| `Auth:SignUp` | `Open` (default), `Closed` | `Closed`: nobody can create an account through the UI or the API. |
| `Auth:Admin:Email`, `Auth:Admin:Password` | | The first admin, created at startup if no admin exists. Needed with `SignUp = Closed`. |
| `ConnectionStrings:AppDb` | | The app database. Default: `Data Source=data/mdbnavigator.db`. A relative path is taken from the app's folder. Used with `Auth:Mode = None` too, for the local user's saved connections. |
| `RateLimiting:AuthRequestsPerMinute` | default `10` | Requests per minute and IP address to the sign-in, register, password and email endpoints. `0` switches the limit off. The other rate limits (connects, queries) are in [security.md](../security.md#rate-limits-and-captcha). |
| `Captcha:Provider` | `None` (default), `Turnstile`, `Altcha` | Asks for a CAPTCHA when creating an account (and after repeated failed connects). `Turnstile` also needs `Captcha:Turnstile:SiteKey` and `SecretKey`. Details in [security.md](../security.md#rate-limits-and-captcha). |
| `Authentication:{Google\|Microsoft\|GitHub}:ClientId`, `ClientSecret` | | Each provider is switched on only when both values are set. The provider's app must allow the return address `https://{host}/api/auth/signin-google` (or `-microsoft`, `-github`). |
| `Email:Delivery` | `None` (default), `Smtp`, `Log` | Email confirmation and password reset are on with `Smtp`, or with `Log` (Development only: emails go to the log). |
| `Email:FrontendBaseUrl` | | The app's address for links in emails, e.g. `https://mdbnavigator.example.com`. Required when email is on. |
| `Email:FromAddress`, `Email:FromName` | | The sender. `FromName` is `MDBNavigator` in `appsettings.json`. |
| `Email:Smtp:Host`, `Port` (587), `Username`, `Password` | `smtp-relay.brevo.com`, `587` (in `appsettings.json`) | The mail server. Host and port default to Brevo, so only the login is configured. Port 465 uses TLS from the start, any other port STARTTLS. The password is a secret (user secrets, environment variable). |

## Server

- **Endpoints** under `/api/auth`: Identity's built-in endpoints (`login`, `confirmEmail`, `resendConfirmationEmail`, `forgotPassword`, `resetPassword`, `manage/info`), plus Identity's `register` behind a check of `Auth:SignUp` and the CAPTCHA, and our own `settings` (anonymous: mode, sign-up, the configured providers, whether email is on, and the CAPTCHA provider with Turnstile's site key), `logout`, `me`, `external/{provider}` and `external/callback`. The signed-in user's own account is under `account`: `GET account`, `POST account/password`, `GET account/link/{provider}` and `account/link/callback`, `DELETE account/logins/{provider}`, `POST account/delete`.
- **Bearer tokens:** Identity's login can also return a bearer token (`useCookies=false`), for API clients and tools such as `MDBNavigator.API.http`. The UI uses only the cookie.
- **Session cookie:** `mdbnav_session`, HttpOnly, `Secure` outside development, `SameSite=Lax`, with a 14-day sliding expiry. Lax still keeps the cookie off cross-site POST requests, and it lets the social-login redirect back from the provider work. Our GET requests don't change anything.
- **Passwords:** at least 10 characters, with no rules about digits or symbols. Length matters more than composition, as current NIST guidance says.
- **Sign-up CAPTCHA:** with `Captcha:Provider` set, `register` needs a solved CAPTCHA in the `Captcha-Token` header (Identity's request body can't be extended), or it answers `428`. It is checked before Identity looks at the body, so a token is used up even when the email turns out to be taken. Provider sign-in asks for no CAPTCHA: the provider has checked the person.
- **Lockout:** 5 failed attempts lock the account for 5 minutes. The sign-in, register, password and email endpoints are rate limited per IP address. `me`, `settings` and `logout` are not, because the UI calls them on every load.
- **Security headers:** a Content Security Policy and the usual headers on every response ([security.md](../security.md#security-headers)). With Turnstile, the policy allows Cloudflare's script and iframe.
- **Social login:** the browser goes to `/api/auth/external/{provider}?returnTo=…`, then to the provider, and back through `/api/auth/external/callback`, which redirects into the app or to `/login?error=…`. `returnTo` must be a path on this site; anything else becomes `/`.
  - The rules below and the redirects come from the [`Gatehouse.Accounts`](https://www.nuget.org/packages/Gatehouse.Accounts) package (0.6d), set to refuse an unconfirmed account (`UnconfirmedAccountWithSameEmail = Refuse`). MDBNavigator adds the new user, closed sign-up and the rate limit.
  - **Linking to an existing account** (same email) happens only when **the provider verified the email and the account has confirmed it**. Otherwise someone could register the address first, with a password or through a provider that doesn't verify emails, and end up sharing the real owner's account. In that case the user signs in with the password and links the provider from the account page (0.1e). A locked-out account is refused (`external-locked-out`).
  - **Which providers verify:** Google says so per login (`verified_email`). GitHub returns only verified addresses (with the `user:email` scope, also a private primary one). Microsoft is treated as unverified, because work accounts can carry an address their organization never checked.
  - **A new account** through a provider has its email confirmed only when the provider verified it. With `Auth:SignUp = Closed`, no new accounts are created this way; existing ones can still sign in.
  - **Error codes** for the sign-in page: `external-cancelled`, `external-failed`, `external-no-email`, `external-email-in-use`, `external-locked-out`, `external-sign-up-closed`.
- **Email** is optional. Without it, accounts work right away, and an admin resets passwords. Each email that would have been sent is then a warning in the log, without the address. With it:
  - A new account gets a confirmation link and must confirm before **signing in with a password**. Signing in through a provider doesn't require it; the provider vouches for the person.
  - **Turning email on later** affects existing accounts: their emails were never confirmed, so their next password sign-in is refused until they confirm. The sign-in page offers to resend the link.
  - Links point to UI pages (`/confirm-email`, `/reset-password`) under `Email:FrontendBaseUrl`. The address is configured, never taken from the request, so a forged `Host` header can't turn a reset link into a link to another site.
  - "Forgot password" answers the same whether or not the account exists, and sends nothing for unknown or unconfirmed addresses. A reset code works once.
  - A failed send is logged (without the address and without the mail server's answer, which can hold it) rather than failing the request; the user can ask for the email again.
  - Invalid email settings stop the app at startup with a message.
- **Sessions:** the session id becomes `userId:tabId`. The tab id still comes from the `id` header. The SignalR hub requires sign-in and puts each connection in the group of its own `userId:tabId`. It no longer trusts the `applicationId` query string.
- **Data Protection keys** are stored in the app database, so cookies stay valid across restarts and containers.
- **Deleting an account** first lets every module remove what it keeps about the user (`IUserDataEraser`: saved connections, saved queries, cached connections, running queries), then deletes the account. It is not one transaction: if deleting the account fails after that, the account is still there without its saved connections, never the other way round. Saved connections and saved queries have no foreign key to `users`, because the local user of `Auth:Mode = None` has no row there.
- **Migrations** run at startup.
- **`Auth:Mode = None`** registers no Identity. The app database is still created and migrated, for the saved connections of the one local user (`local`); no roles or admin are seeded. Every request must come from the local machine, and all of them act as that user.
- **Development** uses accounts with `Email:Delivery = Log` (confirmation links appear in the API's output). The Vite dev server proxies to the API's HTTP port and keeps the browser's host, so the provider return address is `http://localhost:3000/api/auth/signin-{provider}`: register that in each provider's app for development.
- **No CORS:** the UI always comes from the API's origin.
- **Roles:** `Admin` exists from the start. In Phase 0 it has no extra screens; user management comes with the team edition.

## UI

### Opening the app

1. The app asks `GET /api/auth/me`. A short loading state shows meanwhile.
2. Not signed in: the sign-in page.
3. Signed in: the workspace, as today. The connect dialog opens if there are no connections yet.

With `Auth:Mode = None` there is no sign-in page, and a "Local mode" label takes the place of the user menu.

### Pages

Pages use `react-router`. Email links and the social-login return need real addresses.

| Path | Page | Shown when |
|---|---|---|
| `/login` | Sign in: provider buttons, then email and password, "Forgot password?", "Create one" | Always (in `Accounts` mode). `?error=` shows the social-login error. |
| `/register` | Create account: provider buttons, then email, password and password rules, and the CAPTCHA when one is set | `SignUp = Open` |
| `/check-inbox` | "We sent a link to …", with "Send again" | After registering, when SMTP is configured |
| `/confirm-email` | "Your email is confirmed", with "Sign in" | From the email link |
| `/forgot-password` | Email field. The answer never reveals whether an account exists. | SMTP configured |
| `/reset-password` | New password | From the email link |
| `/account` | Change or set password, linked providers, delete account | Signed in |
| `/` | The workspace | Signed in, or `Auth:Mode = None` |

Only the providers that are configured get a button. The pages use the shared form controls in `src/ui/common` (text fields, buttons, notices), in their large size.

### Top bar

The workspace gets a slim top bar: the app name on the left, the user menu on the right (email, how you signed in, Log out). It sits above dialogs, so Log out stays reachable while the mandatory connect dialog is open. The UI refresh will add more to it later: a connect button, the dark mode switch, help. The account page shows the same bar; the app name in it leads back to the workspace.

### Edge cases

- **Session expired:** any 401 shows the sign-in page ("Your session has ended"). The workspace stays mounted, only hidden, so when the same user signs in again with a password, every tab, query, result and connection is still there (the server keys connections by `userId:tabId`, which hasn't changed). The request that got the 401 says the session had ended and should be run again. Signing in through a provider leaves the page, so the open tabs are lost in that case.
- **Log out:** reloads the page into `/login`, which clears every tab, result and connection from memory.
- **Another user signs in on the same tab:** their `userId` differs, so they get "Not connected" instead of the previous user's connections.
- **Result stream:** the hub checks the sign-in when it connects. A hub connection that can't reconnect shows as disconnected; the next API call then gets the 401 and shows the sign-in page.
- **Account deleted:** the user's saved queries are removed, their cached connections are removed, and their running queries are cancelled.
- **Users who signed up through a provider** have no password. The account page offers "Set password" instead of "Change password".

### Account page

Opened from the user menu ("Account"), under the workspace's top bar.

- **Password:** change it (current password required) or set a first one. This session stays signed in; the account's other sessions are signed out at their next check (Identity's default: every 30 minutes).
- **Sign-in providers:** every configured provider, with Link or Unlink. Linking is a round trip through the provider and back to `/account`. It needs no email match, because the user proves both accounts by signing in to each, and the user id travels with the request and is checked on the way back. A provider account already linked to another MDBNavigator account is refused. The last way to sign in (no password, one provider) can't be unlinked.
- **Delete account:** needs the password, or for an account without one, its email typed in. The last admin can't delete their account. Deleting removes the account and its provider links, signs out, and on the server forgets the user's cached connections and cancels their running queries, in all their tabs.
- The workspace stays hidden but mounted while the page is open, and its dialogs (e.g. the mandatory connect dialog) don't show over it.

## Demo guests

Roadmap 0.5b. With `Demo:Enabled`, invited people try the app without an account of their own. The limits and why they are there: [security.md](../security.md#public-demo). Settings: the README's [Configuration](../../README.md#configuration).

- **Visitors and guests are kept apart.** A visitor (`demo_visitors`: name, email, terms version and time, visits) is the person; a guest is a throwaway Identity account (role `Guest`) for one session. A visitor is created, or updated, when a link is used, never by the form alone. A new visitor keeps the name of the invite code they came by (`invite_name`, from `Demo:InviteCodes`); joining again through another link doesn't change it.
- **Flow:** `/?code=` (start page) → `/demo?code=` (form) → `POST /api/demo/join` → email → `/demo/start?token=` → Start (`POST /api/demo/start`) → the workspace, connected to the demo database (`POST /api/demo/connect`). Returning visitors: `/demo/sign-in` → `POST /api/demo/sign-in-link` → the same email and start page. Both forms show the demo terms; the version agreed to (`DemoTerms.Version` on the server, `DEMO_TERMS_VERSION` in the UI, kept equal) is recorded.
- **Session:** the cookie is persistent with `ExpiresUtc` at the session's end and `AllowRefresh = false`. The cookie's `OnValidatePrincipal` runs Identity's check, then for guests checks that their session row (`demo_guest_sessions`) hasn't ended.
- **Ending:** at the end of the countdown, on "End the demo" (`logout`) and on a 401, the UI does a full load of `/demo/ended`. `logout` deletes a guest's account at once; otherwise the clean-up job does it within a minute.
- **Blocks** (roadmap 0.5b2): too many refused actions in one session end it and block the visitor (`demo_visitors.blocked_until_utc`, `Demo:BlockHours`). A blocked visitor's start gets `403` and leaves the link unused; their link requests get the usual answer and no email. Counting is done by `DemoViolations`, which the other modules reach through `IViolationRecorder` (SharedKernel).
- **What guests can't do:** `/account` and its endpoints, Identity's `manage/*`. In the UI the user menu shows the visitor's name, "Demo session" and "End the demo", and the top bar a countdown ("Demo · 7 min left", in seconds during the last minute), counted from the server's `secondsLeft`.

| Path | Page |
|---|---|
| `/` | Start page (demo on, not signed in): what MDBNavigator is, with "Try the demo" when the link has `?code=`, or for everyone when the demo has a public invite code (`Demo:InviteCodes`, `Public`) |
| `/demo` | Invite form with `?code=`; without it, the same form with the public invite code, or a note that the demo is by invitation when there is none |
| `/demo/sign-in` | A returning visitor's form (email and terms) |
| `/demo/check-inbox` | "A link is on its way", the same whether or not one was sent |
| `/demo/start` | The emailed link: Start begins the session |
| `/demo/ended` | After the session |

The sign-in page links returning demo visitors to `/demo/sign-in`.

## Open questions


- **`Auth:Mode = None` inside Docker.** Requests reach the container from the Docker network, not from loopback, so the local-machine check would reject them. Decide in 0.4 whether `None` is allowed there, and how.
- **Two-factor authentication.** Identity supports it, but it's not planned for Phase 0.

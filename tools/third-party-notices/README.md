# Third-party notices

Writes `THIRD-PARTY-NOTICES.txt` at the repository root: the packages inside the app's image and their licences. The licences ask for that when the software is passed on, and the image carries the file as `/app/THIRD-PARTY-NOTICES.txt`.

- **.NET packages:** those in the published API's `MDBNavigator.API.deps.json`.
- **UI packages:** those whose files Vite puts into the bundle and its web workers, so the script builds the UI (in memory, `dist` stays as it is). `package.json` doesn't tell: its dependencies include build tools, which nobody gets.
- **Only allowed licences** (`ALLOWED` in the script: MIT, Apache-2.0, BSD, ISC, PostgreSQL). Any other ends the script with the package's name.
- **One exception by name** (`BY_NAME`): `Oracle.ManagedDataAccess.Core`, which isn't open source but may be passed on (the owner's decision, [docs/specs/oracle.md](../../docs/specs/oracle.md), decision 3). Its `LICENSE.txt` and `info.txt` go into the file, and the script ends when one is missing. It is by name and not by licence, so that no other package slips through.
- What the base image contains (Debian or Ubuntu, .NET) has its licences in the image already.

## Running it

Again after a package was added, removed or replaced. CI fails when the file isn't up to date. Versions aren't in it, so most updates change nothing.

```sh
cd mdb-navigator-ui && npm ci && cd ..
dotnet publish src/MDBNavigator.API/MDBNavigator.API.csproj -c Release -o <scratch>/publish -p:UseAppHost=false
node tools/third-party-notices/make.mjs <scratch>/publish            # writes the file
node tools/third-party-notices/make.mjs --check <scratch>/publish    # only compares
```

It takes under a minute, most of it for the UI. If Node runs out of memory, set `NODE_OPTIONS=--max-old-space-size=4096`.

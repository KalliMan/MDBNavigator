# The website's videos

Scripts that record the video on the website (`website/public/start/tour.mp4`). A headless Edge
walks through the app against sample databases on PostgreSQL, MS SQL Server and MariaDB at a human pace, and nothing
shows on screen while it runs:
- the pointer moves in slight curves and sometimes overshoots
- the typing rhythm is uneven, with one typo fixed on the way
- it pauses over Explain before clicking Analyze

The DevTools screencast captures the frames and ffmpeg turns them into an MP4. Record again when the app's look
changes.

The take, about two minutes with no sound. That the app works with three kinds of server is its point, so the scenes
are spread over them:

PostgreSQL (Pagila, as the demo's read-only `demo_reader`)
1. The connect dialog with the three saved connections; connect, open `public.film` in the tree.
2. A new query, typed with autocomplete filling in `inventory` and `film_id`.
3. Run it, sort the `copies` column.
4. Explain Analyze: the plan tree with real times.
5. `select * from demo.measurements`: a million rows stream in, Stop partway.

MS SQL Server (Sakila, as `sample`, who may write)

6. Connect; Ask AI writes "Top 10 customers by total payments" in T-SQL, inserted into the editor and run.
7. Import CSV: `new_films.csv` into a new table, with the suggested column types; then its rows.

MariaDB (Sakila, as `sample`)

8. Connect; the ER diagram: zoom in, click `film` to light up its relations.
9. Edit Data on `customer`: change an email, review the statement, apply.
10. Copy Table: `rental` into the database `demo`.
11. Switch to the dark theme.

Scenes 7, 9 and 10 write, which guests of the public demo can't. `npm run db:reset` puts the data back, and
`npm run record` does that itself before every take.

## What it needs

- Docker running, the .NET SDK, Node, and Edge (another Chromium works with `BROWSER_CHANNEL`, e.g. `chrome`).
- About 3 GB of free memory for the three database containers: SQL Server alone takes 2 GB. Starting it accepts
  SQL Server's licence (the free Developer edition, for development and tests).
- ffmpeg: `winget install Gyan.FFmpeg`. The scripts find it on PATH, in winget's folder, or in `FFMPEG`.
- An AI service for the Ask AI scene: `Assistant:Providers` in the API project's user secrets (root README,
  "Configuration"). `npm run api` hands those settings to its own process and writes them nowhere. The take sends a
  few requests.
- Ports 5199, 5198, 5197 (the stand-in), 55432 (PostgreSQL), 41433 (SQL Server) and 53307 (MariaDB) free. The scripts never touch the
  Compose stack, `src/MDBNavigator.API/data` or ports 3000–3002.

## Recording

From this folder:

```sh
npm install
npm run db            # the three sample databases, in containers mdbnav-video-db, -mssql and -mariadb (the first time
                      # a few minutes: they load their data)
npm run build-app     # the API and the production UI into work/build
npm run api           # leave running (port 5199); the rest in a second terminal
npm run setup         # the throwaway account and the three saved connections
npm run dry           # optional: the walk with a screenshot per scene in work/shots/
npm run record        # the take, into work/frames/
npm run encode        # work/tour.mp4 and work/tour-poster.jpg: watch it
```

To try another take, set `SEED` before `npm run record`, e.g. `SEED=12`. The pointer's paths and the typing rhythm
change, the scenes don't. `npm run record` prints the time of each scene; the video starts about four seconds after
that clock. Choose the poster frame with `POSTER_AT=<seconds>` (the default is the ER diagram of the last take) and
change the quality with `CRF` (lower is sharper and larger). The page allows about 10 MB, because the file ships
inside the Docker image.

The take stops with an error when a scene went wrong: the assistant's query failed (its answers differ from run to
run), or Stop came after the last of the million rows (`STREAM_MS`, the wait before Stop, is 600 by default). Record
again.

## Putting it on the website

```sh
npm run install-video   # copies both files into website/public/start/
```

If the frame size changed, update `width` and `height` in `website/src/components/startPageMedia.ts`.
Then build and check the website ([tools/a11y-scan](../a11y-scan/README.md), "The website").

The demo's own start page is small and has no video. It is checked here too:

```sh
npm run build-app
npm run api:demo      # port 5198 with the demo on; stop the other API first or keep both
npm run check-page    # one line per check: the links, nothing is wider than the window, no errors
```

`check-page` leaves `work/start-page.png`, `start-page-dark.png` and `start-page-390.png`.

Afterwards: Ctrl+C the API, `npm run db:down` (removes the three containers with their data).

## The four short movies

The website has four short movies above the tour: a question to the AI assistant (`ai`), a slow query and its plan
(`slow`), four tables copied from PostgreSQL to SQL Server (`copy`), and a stored procedure converted to PostgreSQL
(`convert`). They are filmed at 1440×810 with an account and two connections of their own, and need PostgreSQL and SQL
Server only. `ai` and `convert` need the real AI service (the user secrets, as for the tour), because its name shows in
the dialogs.

```sh
npm run db -- postgres mssql && npm run build-app && npm run api   # the last one keeps running
npm run setup:movies
npm run movie -- ai && npm run cut -- ai        # then slow, copy and convert
```

`cut` makes `work/movie-<name>.mp4`, its poster and `work/sheet-<name>.jpg`. Look at the sheet and watch the movie,
then `npm run cut -- <name> --install` copies both files into `website/public/start/`. The website shows a movie only
when `filmed` is true for it in `website/src/components/startPageMovies.ts`, as it is for all four. A scene names moments
(cues), which `cut` reads from `work/frames-<name>/cues.json`:

- `start`: the movie begins here
- `wait`, `waited`: the AI service is answering, or the slow query is running; however long it took,
  the movie shows 1.2 seconds of it
- `poster`: the still picture before the movie plays

The movie is played 1.25 times faster (`SPEED`); `CRF` changes the quality. Film the movies again when the Copy Tables
or Convert dialogs or the plan viewer change.

To try the scripts without an AI service, run `npm run standin` (port 5197) and `npm run api:standin` in place of
`npm run api`. The dialogs then name "Stand-in (not an AI)": such a movie is never installed.

## Putting it on GitHub

The repository's README shows the same video under "A short tour". GitHub plays a video there only from a file
uploaded on github.com, so the README holds an address of its own, not the path of `tour.mp4`, and a new take
doesn't reach it by itself:

1. On github.com, drag the new `tour.mp4` into any comment box of the repository (GitHub's limit is 10 MB). The
   comment doesn't have to be posted.
2. Replace the `https://github.com/user-attachments/assets/...` line in the root `README.md` with the address that
   appears. It has to stay on a line of its own, or GitHub shows a link instead of a player.

## Things to know

- **Row limit:** the API for the take allows a million rows per result. With the default 100,000 the stream finishes
  in a quarter of a second, before Stop can be pressed. The public demo stops each run at 50,000.
- **127.0.0.1, not localhost:** the saved connections name the address. `localhost` is tried as `::1` first, where the
  containers don't listen, and every request to PostgreSQL or SQL Server then takes two seconds longer.
- **The "Saved" notice:** connecting with a saved connection saves it again and says so. The take hides that one
  notice (`record.mjs`, the script it adds to the page); every other notice shows.
- **Lists of a `<select>`:** the operating system draws them, so a headless browser has none to film. The pointer
  presses the field and the value changes.
- **The file dialog** is the operating system's too: the click on Choose File is real, the file is handed over by
  the script.
- **Frame size:** frames are 1536×864, the browser's CSS size. The screencast ignores the device scale, and the
  Emulation `scale` override breaks click positions.
- **Production mode:** both APIs run as Production, so the user secrets (real SMTP, CAPTCHA, sign-in providers)
  never load. In Production, open sign-up blocks local addresses, so the connection guard is set to allow
  `localhost` alone, as the public demo allows only its sample database.
- **What the script relies on:** if a scene fails after a UI change, it is usually one of these:
  - a new query tab starts with template text (Ctrl+A first)
  - Monaco's suggestion list takes Enter (Escape first)
  - the tree opens down to the connection's database by itself
  - tree rows are found by their path of labels (`treeNode`): three servers have a "Databases" row each
  - ER diagram tables are keyed `["schema","name"]`, and on MySQL and MariaDB the database's name stands for the schema
  - a dialog's main button (Copy) is disabled until the dialog has loaded the target's tables

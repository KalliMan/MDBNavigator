# Start page video

Scripts that record the video on the public start page (`mdb-navigator-ui/public/start/tour.mp4`). A headless Edge
walks through the app against the sample database at a human pace, and nothing shows on screen while it runs:
- the pointer moves in slight curves and sometimes overshoots
- the typing rhythm is uneven, with one typo fixed on the way
- it pauses over Explain before clicking Analyze

The DevTools screencast captures the frames and ffmpeg turns them into an MP4. Record again when the app's look
changes.

The take, about 75 s with no sound:
1. Connect to the sample database, open `public.film` in the tree.
2. A new query, typed with autocomplete filling in `inventory` and `film_id`.
3. Run it, sort the `copies` column.
4. Explain Analyze: the plan tree with real times.
5. `select * from demo.measurements`: a million rows stream in, Stop partway.
6. The ER diagram: zoom in, click `film` to light up its relations, drag a table.
7. Switch to the dark theme.

## What it needs

- Docker running, the .NET SDK, Node, and Edge (another Chromium works with `BROWSER_CHANNEL`, e.g. `chrome`).
- ffmpeg: `winget install Gyan.FFmpeg`. The scripts find it on PATH, in winget's folder, or in `FFMPEG`.
- Ports 5199, 5198 and 55432 free. The scripts never touch the Compose stack, `src/MDBNavigator.API/data` or
  ports 3000–3002.

## Recording

From this folder:

```sh
npm install
npm run db            # the sample database in container mdbnav-video-db on 127.0.0.1:55432
npm run build-app     # the API and the production UI into work/build
npm run api           # leave running (port 5199); the rest in a second terminal
npm run setup         # the throwaway account and the saved connection
npm run dry           # optional: the walk with a screenshot per scene in work/shots/
npm run record        # the take, into work/frames/
npm run encode        # work/tour.mp4 and work/tour-poster.jpg: watch it
```

To try another take, set `SEED` before `npm run record`, e.g. `SEED=12`. The pointer's paths and the typing rhythm
change, the scenes don't. If the video is a different size, choose a new poster frame with `POSTER_AT=<seconds>` and
change the quality with `CRF` (lower is sharper and larger). The page allows about 10 MB, because the file ships
inside the Docker image.

## Putting it on the start page

```sh
npm run install-video   # copies both files into mdb-navigator-ui/public/start/
```

If the frame size changed, update `width` and `height` in `mdb-navigator-ui/src/features/start/startPageMedia.ts`.
Rebuild (`npm run build-app`), then check the start page as a visitor sees it:

```sh
npm run api:demo      # port 5198 with the demo on; stop the other API first or keep both
npm run check-page    # the video is there and plays, with no browser errors
```

Afterwards: Ctrl+C the API, `npm run db:down`.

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
  in about 2.5 s, before Stop can be pressed. The public demo stops each run at 50,000.
- **Frame size:** frames are 1536×864, the browser's CSS size. The screencast ignores the device scale, and the
  Emulation `scale` override breaks click positions.
- **Production mode:** both APIs run as Production, so the user secrets (real SMTP, CAPTCHA, sign-in providers)
  never load. In Production, open sign-up blocks local addresses, so the connection guard is set to allow
  `localhost` alone, as the public demo allows only its sample database.
- **What the script relies on:** if a scene fails after a UI change, it is usually one of these:
  - a new query tab starts with template text (Ctrl+A first)
  - Monaco's suggestion list takes Enter (Escape first)
  - the tree opens down to Tables by itself
  - ER diagram tables are keyed `["schema","name"]`

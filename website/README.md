# The website

The static pages of [mdbnavigator.com](https://mdbnavigator.com/). The demo and the app are not here: the app is in
`mdb-navigator-ui`, and nothing is imported between the two.

```sh
npm ci
npm run dev       # while writing
npm run check && npm test
npm run build     # into dist/
npm run preview   # the built site on http://localhost:4173
```

The checks of the built site are in [tools/a11y-scan](../tools/a11y-scan/README.md): with the preview running,
`npm run check:website` there.

- The build writes each page's text into its own HTML file (`prerender.mjs`), so crawlers read it without running a
  script. The browser takes the same page over, for the movies and the copy button. So a component renders the same on
  both sides: no `window`, date or random value while rendering.
- A new page is a component in `src/pages/` and an entry in `src/pages.tsx`.
- The pages of the databases are data in `src/databases.ts`, drawn by `DatabasePage.tsx`. A table that is wider than a
  phone goes into `ScrollTable`.
- The topic pages are the exception: finished HTML in `public/<name>/index.html`, without any script, with styles and
  pictures in `public/topics/`. The build adds them to the sitemap. A new one also needs an entry in `GUIDES`
  (`src/site.ts`) and a link in the other topic pages; `npm run check:topics` in `tools/a11y-scan` checks them.
- No `style={…}` in a component: the security policy blocks it in the finished HTML.
- Every file in `public/` is online, even when no page links to it.
- A push to `master` publishes the site (`.github/workflows/website.yml`).

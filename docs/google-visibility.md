# Being found on Google

What to do so that people find MDB Navigator. State on 2026-12-30.

The basics are already in place: redirect, canonical address, sitemap, robots.txt, description, structured data, and Search Console for `mdbnavigator.com`. What is missing is a public release, pages that match what people search for, and links from other sites. The new start page alone changes little.

## Before the `website` branch is merged

- [x] Title and link preview title say "SQL client"; the name is "MDB Navigator" in the UI.
- [x] Run the accessibility scan again with `A11Y_START_URL` after the name change: passed on 2026-12-30.

## After the merge, in this order

- [ ] Update the server and look at the live page on a computer and a phone.
- [ ] In Search Console, submit `https://mdbnavigator.com/sitemap.xml`, and request indexing of `https://mdbnavigator.com/`, `/features/`, `/copy-tables/` and the four topic pages.
- [ ] Link the topic pages from the README.
- [ ] Release v1.0.0 with the public Docker image ([releasing.md](releasing.md)). This is likely to help most: directories and reviewers want something that runs with one command.
- [ ] Get listed: AlternativeTo (as an [alternative to DBeaver](https://alternativeto.net/software/dbeaver/?license=opensource)), Unraid, FerretDB's list of tools if there is one, and awesome-selfhosted (check its rules: it may want a first release that is some months old).
- [ ] Post once each on Show HN and r/selfhosted, after the release. Other places: r/PostgreSQL, r/SQLServer, awesome-postgres, articles.

## Without waiting for the merge

- [ ] Film the Ask AI and convert movies with the real AI service (step 9 of [plans/0.5g-start-page.md](plans/0.5g-start-page.md)). The ones filmed so far show answers written by hand, so the website leaves them out.
- [ ] GitHub: add a social preview picture (**Settings** → **General** → **Social preview**), e.g. `website/public/start/app.png`.
- [ ] YouTube (channel "MDB Navigator"): upload the tour, then link it from the README. The website keeps its own copy, because its security policy blocks YouTube embeds.
- [ ] Demo terms and emails: use the spelling "MDB Navigator" there too. The terms need a new terms version.
- [ ] After 2.14b, film the copy movie again.

### The tour on YouTube

File `website/public/start/tour.mp4`, thumbnail `tour-poster.jpg` beside it. Visibility Public, "not made for kids", category Science & Technology, language English.

Title:

```
Open-source SQL client in your browser: PostgreSQL, SQL Server, MariaDB (2-minute tour)
```

Description:

```
MDB Navigator is an open-source SQL client that runs in your browser. This tour shows PostgreSQL, MS SQL Server and MariaDB in one window: a query and its plan, a million rows streaming in, a CSV import, and a table copied from one database to another.

Website and demo: https://mdbnavigator.com/
Source code (Apache 2.0): https://github.com/KalliMan/MDBNavigator

It also works with MySQL, SQLite and MongoDB. No sound in this video.
```

For later videos: one topic each, with a title that says what people search for; 30 to 60 seconds showing the whole task.

## Later, each needs its own plan

- Done (0.5i): **a page per search topic,** the first four, in `website/public/` ([plan](plans/0.5i-topic-pages.md)). After a few weeks, Search Console's list of queries shows which to write next.
- Done (0.5h): **the start page's text is in the HTML.** Many crawlers, AI ones included, don't run the script.
- Decided (0.5h): the public pages are on `mdbnavigator.com`, and `demo.` is only for the demo. Expect some movement in Search Console.

## Not worth doing

- Star ratings: Google needs a real rating or review. Never invent one.
- FAQ markup and keyword tags.

## To check

Mid-January 2027: that Search Console shows `https://mdbnavigator.com/` as the canonical address.

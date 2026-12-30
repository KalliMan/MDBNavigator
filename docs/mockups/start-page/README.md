# Start page (mock-up)

The new public start page. The clickable mock-up is on the design canvas: https://claude.ai/artifact/ExVGjh61ZLVQ1zQV5NNDsN (private to the owner). `start-page.dc.html` is its source. The build plan: [0.5g-start-page.md](../../plans/0.5g-start-page.md).

The page has since been built, so the source is all that is kept here: the movies are in `website/public/start/` (those that are shown), and the scripts that film them in [tools/start-video](../../../tools/start-video/README.md).

**`movie-ai.mp4` and `movie-convert.mp4` must be filmed again before the page goes live.** The AI service refused requests (HTTP 429) the day they were made, so both answers were prepared by hand and served by a stand-in, although the dialogs name Cloudflare Workers AI. The SQL is real: the query ran, and the converted function was created on PostgreSQL and returns the same customers as the procedure on SQL Server.

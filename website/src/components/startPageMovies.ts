// The four short movies at the top of the front page. tools/start-video records them (movies.mjs).
export type MovieKey = 'ai' | 'slow' | 'copy' | 'convert';

export interface StartPageMovie {
  key: MovieKey;
  tab: string;             // the button's text
  caption: string;
  label: string;           // for screen readers: what the movie shows
  note: string;            // the line under it
  src: string;
  poster: string;
  panel: string;           // the background behind the movie
  ink: string;             // the chosen button's text
  filmed: boolean;         // false: not filmed with the real AI service yet, so not shown (docs/plans/0.5g-start-page.md, step 9)
}

// In the order they play. The class names are written out in full, or Tailwind doesn't find them.
export const START_PAGE_MOVIES: readonly StartPageMovie[] = [
  {
    key: 'ai',
    tab: 'Ask AI',
    caption: 'Ask in plain words. Get the query.',
    label: 'A question typed to the AI assistant, the query it writes, and the result',
    note: 'You decide what runs: the assistant writes the query and never runs it by itself.',
    src: '/start/movie-ai.mp4',
    poster: '/start/movie-ai-poster.jpg',
    panel: 'bg-panel-blue',
    ink: 'text-[#1e3a8a]',
    filmed: true,
  },
  {
    key: 'slow',
    tab: 'Slow query',
    caption: 'See the slow step. Fix the query.',
    label: 'A slow query, its plan with the slow step marked, and the rewritten query running in a fraction of the time',
    note: 'You can try it in the demo: the table with a million sensor readings is there too.',
    src: '/start/movie-slow.mp4',
    poster: '/start/movie-slow-poster.jpg',
    panel: 'bg-panel-teal',
    ink: 'text-[#115e59]',
    filmed: true,
  },
  {
    key: 'copy',
    tab: 'Copy tables',
    caption: 'Pick the tables. Copy them in one go.',
    label: 'Four tables picked, reviewed and copied from PostgreSQL to MS SQL Server',
    note: 'Copying works in your own installation. In the demo, the databases are read-only.',
    src: '/start/movie-copy.mp4',
    poster: '/start/movie-copy-poster.jpg',
    panel: 'bg-panel-navy',
    ink: 'text-[#172554]',
    filmed: true,
  },
  {
    key: 'convert',
    tab: 'Convert procedures',
    caption: 'AI rewrites the code. You check it.',
    label: 'A stored procedure converted from MS SQL Server to PostgreSQL with AI, reviewed and created',
    note: 'Converting works in your own installation. In the demo, the databases are read-only.',
    src: '/start/movie-convert.mp4',
    poster: '/start/movie-convert-poster.jpg',
    panel: 'bg-panel-violet',
    ink: 'text-[#5b21b6]',
    filmed: true,
  },
];

export const START_PAGE_MOVIE_SIZE = { width: 1440, height: 810 };

// A movie whose answers were written by hand must not go live, so only the filmed ones show.
export function filmedMovies(movies: readonly StartPageMovie[] = START_PAGE_MOVIES): StartPageMovie[] {
  return movies.filter(movie => movie.filmed);
}

// The movie that plays after this one; after the last one, the first again.
export function nextMovie(movies: readonly StartPageMovie[], key: MovieKey): MovieKey {
  const index = movies.findIndex(movie => movie.key === key);
  return movies[(index + 1) % movies.length].key;
}

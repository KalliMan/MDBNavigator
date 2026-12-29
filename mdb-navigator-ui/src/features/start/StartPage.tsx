import { Fragment, useEffect } from "react";
import { Link, useSearchParams } from "react-router";
import useAuth from "../../contexts/auth/useAuth";
import { buttonClass } from "../../ui/common/controlStyles";
import { ButtonType } from "../../ui/common/ButtonType.enum";
import { countVisit } from "./countVisit";
import { demoServerNames, ferretDbNote } from "../demo/demoSamples";
import { START_PAGE_VIDEO } from "./startPageMedia";

const GITHUB_URL = 'https://github.com/KalliMan/MDBNavigator';

// The same lines as in the README, "Run it with Docker": change both together. They build the app, because no image of it
// is published yet.
const RUN_COMMANDS = `git clone https://github.com/KalliMan/MDBNavigator.git
cd MDBNavigator
docker compose up --build`;

// What the app connects to, named right under the heading: before, a visitor (and a search engine) had to find the
// names in the small print and in the cards below.
const DATABASES = ['PostgreSQL', 'MS SQL Server', 'MySQL', 'MariaDB', 'SQLite', 'MongoDB'];

const FEATURES = [
  { title: 'Streamed results', text: 'The first rows of a million-row result show at once; cancel at any time.' },
  { title: 'Autocomplete', text: 'The connected database\'s own tables and columns as you type, and a failed statement\'s error marked in place.' },
  { title: 'ER diagram', text: 'Tables and their foreign keys, laid out automatically; zoom, pan and drag.' },
  { title: 'Query plans', text: 'Explain and Explain Analyze as a tree, with the expensive steps and bad row estimates marked.' },
  // Only where the server has an assistant set up (settings.assistant): a page must not promise what its own
  // installation doesn't offer.
  { title: 'AI assistant', text: 'Ask AI writes a query from your description, explains one, or suggests a fix for a failed one. It never runs anything by itself.', assistantOnly: true },
  { title: 'Grid, history, saved queries', text: 'One tab per result set with sort, filter and export; every run remembered; queries saved by name.' },
  { title: 'Copy tables across databases', text: 'Between PostgreSQL, MS SQL Server, MySQL, MariaDB and SQLite. A review comes first: each column\'s new type, and what would be lost.' },
  { title: 'MongoDB documents', text: 'Collections with their fields in the tree, and mongosh\'s commands in the editor: find, aggregate, insert and more. FerretDB too.' },
  { title: 'SQLite files', text: 'On your own installation: name a folder, and each file in it opens like a database. Not part of this demo.' },
  { title: 'Open source', text: 'ASP.NET Core and React, under the Apache 2.0 licence. Free to run on your own computer or server.' },
];

// Taken as a demo guest on the sample database, so they show what a visitor gets (and no one's own servers or
// email). width/height are the files' pixel sizes (2x screenshots); they reserve the space before the image loads.
const SHOWCASE = [
  {
    src: '/start/diagram.png', width: 1852, height: 1056, maxWidth: '',
    alt: 'The ER diagram of the sample database: tables with their columns, foreign keys as lines',
    caption: 'The ER diagram, built from the foreign keys.',
  },
  {
    src: '/start/plan.png', width: 2492, height: 620, maxWidth: '',
    alt: 'An Explain Analyze plan as a tree, with rows estimated and actual and each step\'s share of the time',
    caption: 'Explain Analyze: where the time goes, and where the row estimates were off.',
  },
  {
    src: '/start/autocomplete.png', width: 1470, height: 640, maxWidth: 'max-w-xl',
    alt: 'Autocomplete listing the columns of the film table after "f."',
    caption: 'Autocomplete with the database\'s own tables and columns.',
  },
];

// "/" for anyone who isn't signed in, when the demo is on (see Root): what MDBNavigator is, for visitors who won't sign
// up. Open to everyone; "Try the demo" shows with a ?code=... in the link, or for everyone when the demo has a public
// invite code. The code is not checked here, only when the join form is sent (DemoJoinPage), so this page gives nobody a
// way to test codes without a CAPTCHA.
// Images and video are served by the app itself: the Content Security Policy allows no other source.
export default function StartPage() {
  const { settings } = useAuth();
  const [searchParams] = useSearchParams();
  const code = searchParams.get('code')?.trim() || null;
  const canJoin = !!(code ?? settings?.demo?.publicInviteCode);
  const minutes = settings?.demo?.sessionMinutes ?? 10;
  const servers = demoServerNames(settings?.demo);
  const note = ferretDbNote(settings?.demo);
  const features = FEATURES.filter(feature => !feature.assistantOnly || !!settings?.assistant);

  useEffect(countVisit, []);

  return (
    <div className="min-h-screen bg-surface text-fg">
      <header className="mx-auto flex w-full max-w-5xl items-center justify-between px-4 py-4">
        <div className="flex items-center gap-2">
          <img src="/icon.svg" alt="" className="h-8 w-8" />
          <span className="text-lg font-semibold">MDBNavigator</span>
        </div>
        <div className="flex items-center gap-4">
          <Link to="/contact" className="text-sm font-medium text-accent-strong hover:underline">Contact me</Link>
          <Link to="/login" className="text-sm font-medium text-accent-strong hover:underline">Sign in</Link>
        </div>
      </header>

      <main className="mx-auto grid w-full max-w-5xl gap-10 px-4 pb-12">
        <section className="grid justify-items-center gap-4 pt-6 text-center sm:pt-10">
          <h1 className="text-3xl font-semibold sm:text-4xl">A database navigator and SQL client in your browser</h1>
          <p className="max-w-2xl text-fg-muted">
            Connect to a server, browse its databases, and run SQL or MongoDB commands with results that stream in
            while the query runs. Nothing to install.
          </p>
          <ul aria-label="Supported databases" className="flex max-w-2xl flex-wrap justify-center gap-2">
            {DATABASES.map(name => (
              <li key={name} className="rounded-full border border-line bg-chrome px-3 py-1 text-sm font-semibold">{name}</li>
            ))}
          </ul>
          {canJoin ? (
            <>
              <Link to={code ? `/demo?code=${encodeURIComponent(code)}` : '/demo'} className={buttonClass(ButtonType.primary, 'lg')}>
                Try the demo
              </Link>
              {/* The servers' names in the page's own text colour: in the muted line they were easy to miss. */}
              <p className="max-w-2xl text-fg-muted">
                Free: a {minutes}-minute session with {servers.length > 1 ? 'sample databases on ' : 'a sample database on '}
                {servers.map((name, index) => (
                  <Fragment key={name}>
                    {index > 0 && (index === servers.length - 1 ? ' and ' : ', ')}
                    <strong className="font-semibold text-fg">{name}</strong>
                  </Fragment>
                ))}
                . You get a sign-in link by email.
                {note && <><br /><span className="text-sm">{note}</span></>}
              </p>
            </>
          ) : (
            <p className="text-sm text-fg-muted">The demo is by invitation: open the link you were given.</p>
          )}
          <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={buttonClass(ButtonType.secondary, 'lg')}>
            View on GitHub
          </a>
          <p className="text-sm text-fg-muted">
            Been here before?{' '}
            <Link to="/demo/sign-in" className="font-medium text-accent-strong hover:underline">Get a new link</Link>
          </p>
        </section>

        <section>
          {START_PAGE_VIDEO ? (
            <video
              controls muted playsInline preload="metadata"
              src={START_PAGE_VIDEO.src}
              poster={START_PAGE_VIDEO.poster}
              width={START_PAGE_VIDEO.width}
              height={START_PAGE_VIDEO.height}
              className="h-auto w-full rounded-md border border-line"
            />
          ) : (
            <img
              src="/start/app.png"
              alt="MDBNavigator with the sample database's tables, a query and its result"
              width={2560}
              height={1280}
              className="h-auto w-full rounded-md border border-line"
            />
          )}
        </section>

        <section className="grid gap-6 sm:grid-cols-2 lg:grid-cols-3">
          {features.map(feature => (
            <div key={feature.title}>
              <h2 className="font-semibold">{feature.title}</h2>
              <p className="text-sm text-fg-muted">{feature.text}</p>
            </div>
          ))}
        </section>

        {/* A guest reaches only the samples, and a public server must not take anyone's database password. Their own
            databases they connect from their own copy. The lines wrap, so there is no region to scroll. */}
        <section className="grid gap-3">
          <h2 className="text-xl font-semibold">Connect your own databases</h2>
          <p className="text-fg-muted">The demo connects only to its sample databases. To work with your own, run MDBNavigator on your own computer, so your passwords never leave it. You need Docker and Git, and these three lines:</p>
          <pre className="select-text whitespace-pre-wrap break-words rounded-md border border-line bg-chrome px-3 py-2 font-mono text-[13px]">{RUN_COMMANDS}</pre>
          <p className="text-sm text-fg-muted">
            The first start takes a few minutes. Then open http://localhost:8080; the README has the sign-in and how to reach a database on the same computer. It connects to PostgreSQL, MS SQL Server 2019 or later, MySQL 8.4 or later, MariaDB 11.4 or later, MongoDB 8.0 and FerretDB 2.7, and opens SQLite files.{' '}
            <a href={`${GITHUB_URL}#run-it-with-docker`} target="_blank" rel="noopener noreferrer" className="font-medium text-accent-strong hover:underline">More in the README</a>
          </p>
        </section>

        {SHOWCASE.map(shot => (
          <figure key={shot.src} className="grid justify-items-center gap-2">
            <img
              src={shot.src}
              alt={shot.alt}
              width={shot.width}
              height={shot.height}
              loading="lazy"
              className={`h-auto w-full rounded-md border border-line ${shot.maxWidth}`}
            />
            <figcaption className="text-sm text-fg-muted">{shot.caption}</figcaption>
          </figure>
        ))}
      </main>

      <footer className="mx-auto w-full max-w-5xl px-4 pb-8 text-center text-sm text-fg-muted">
        MDBNavigator · open source ·{' '}
        <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className="hover:underline">GitHub</a>
        {' '}·{' '}
        <Link to="/contact" className="hover:underline">Contact me</Link>
        <p className="mt-1 text-xs">Visits are counted per day, without cookies and without storing addresses.</p>
      </footer>
    </div>
  );
}

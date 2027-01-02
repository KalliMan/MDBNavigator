import { Fragment } from 'react';
import FeatureOverview from '../components/FeatureOverview';
import RunItYourself from '../components/RunItYourself';
import StartMovies from '../components/StartMovies';
import SupportedDatabases from '../components/SupportedDatabases';
import TryTheDemo from '../components/TryTheDemo';
import { START_PAGE_VIDEO } from '../components/startPageMedia';
import { primaryLink, secondaryLink } from '../components/startPageStyles';
import { DEMO_MINUTES, DEMO_SERVERS, TRY_DEMO_URL } from '../site';

// What the app connects to and the demo doesn't have (docs/specs/oracle.md, decision 2; docs/specs/sqlite.md).
const NOT_IN_DEMO = 'Oracle and SQLite are not in the demo.';

// The same words as ferretDbNote in the app (mdb-navigator-ui/src/features/demo/demoSamples.ts). Many know MongoDB and
// not FerretDB.
const FERRETDB_NOTE = "FerretDB is an open-source database that understands MongoDB's commands.";

// What MDB Navigator does, shown in movies and pictures, for visitors who won't sign up.
export default function HomePage() {
  return (
    <>
      {/* The movies are on the first screen, beside the text, and the two stand in the middle of the page (the width of
          wideContainer). In a narrow window the movies follow the text, from edge to edge. */}
      <div className="grid gap-y-7 min-[1180px]:mx-auto min-[1180px]:max-w-[1400px] min-[1180px]:grid-cols-[400px_minmax(0,1fr)] min-[1180px]:gap-x-9 min-[1180px]:px-5 min-[1180px]:pb-10">
        <section className="self-center px-5 pt-3 min-[1180px]:px-0 min-[1180px]:py-4">
          <h1 className="text-[clamp(34px,5vw,44px)] font-bold leading-[1.08] tracking-[-0.025em]">
            <span className="block">Multiple databases.</span>{' '}
            <span className="block">One browser tab.</span>
          </h1>
          <p className="mt-3.5 mb-[18px] max-w-[640px] text-lg leading-normal text-fg-muted">
            An open-source SQL client that runs in your browser. Ask AI for a query, copy tables from one kind of database
            to another, and see why a query is slow.
          </p>
          <div className="flex flex-wrap gap-3">
            <a href={TRY_DEMO_URL} className={primaryLink}>Try the demo</a>
            <a href="#run" className={secondaryLink}>Run it yourself</a>
          </div>
          <p className="mt-3 max-w-[640px] text-[15px] leading-normal text-fg-muted">
            {/* The servers' names in the page's own text colour: in the muted line they were easy to miss. */}
            Free: a {DEMO_MINUTES}-minute session with sample databases on{' '}
            {DEMO_SERVERS.map((name, index) => (
              <Fragment key={name}>
                {index > 0 && (index === DEMO_SERVERS.length - 1 ? ' and ' : ', ')}
                <strong className="font-semibold text-fg">{name}</strong>
              </Fragment>
            ))}
            . You get a sign-in link by email.
            <br />
            {FERRETDB_NOTE} {NOT_IN_DEMO}
          </p>
          <SupportedDatabases />
        </section>
        <StartMovies />
      </div>

      <section id="tour" className="scroll-mt-4 bg-chrome">
        <div className="mx-auto w-full max-w-[1400px] px-5 py-[clamp(40px,5vw,72px)]">
          <div className="mx-auto mb-6 flex max-w-[1200px] flex-wrap items-baseline justify-between gap-x-10 gap-y-2">
            <h2 className="text-[clamp(30px,3.4vw,44px)] font-bold leading-[1.1] tracking-[-0.015em]">See it work in two minutes</h2>
            <p className="max-w-[560px] text-fg-muted">
              PostgreSQL, MS SQL Server and MariaDB in one window: a query, its plan, a million rows streaming in, a CSV
              import and a table copy. No sound.
            </p>
          </div>
          <video
            controls muted playsInline preload="none"
            src={START_PAGE_VIDEO.src}
            poster={START_PAGE_VIDEO.poster}
            width={START_PAGE_VIDEO.width}
            height={START_PAGE_VIDEO.height}
            aria-label="Two-minute tour of MDB Navigator"
            className="block h-auto w-full rounded-md bg-canvas shadow-[0_12px_32px_rgba(31,35,40,0.18)]"
          />
        </div>
      </section>

      <FeatureOverview />
      <RunItYourself />
      <TryTheDemo />
    </>
  );
}

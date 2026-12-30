import { Fragment } from 'react';
import RunItYourself from '../components/RunItYourself';
import StartFeatures from '../components/StartFeatures';
import StartMovies from '../components/StartMovies';
import SupportedDatabases from '../components/SupportedDatabases';
import { START_PAGE_VIDEO } from '../components/startPageMedia';
import { container, focusOutlineOnPanel, largeLink, primaryLink, secondaryLink } from '../components/startPageStyles';
import { DEMO_MINUTES, DEMO_SERVERS, GITHUB_URL, TRY_DEMO_URL } from '../site';

// The same words as ferretDbNote in the app (mdb-navigator-ui/src/features/demo/demoSamples.ts). Many know MongoDB and
// not FerretDB.
const FERRETDB_NOTE = "FerretDB is an open-source database that understands MongoDB's commands.";

// What MDB Navigator does, shown in movies and pictures, for visitors who won't sign up.
export default function HomePage() {
  return (
    <>
      <section className={`${container} flex flex-wrap items-end gap-x-16 gap-y-6 pt-[clamp(24px,3.4vw,44px)] pb-8`}>
        <h1 className="min-w-0 flex-[1_1_480px] text-balance text-[clamp(36px,4.9vw,62px)] font-bold leading-[1.05] tracking-[-0.025em]">
          <span className="block">Multiple databases.</span>{' '}
          <span className="block">One browser tab.</span>
        </h1>
        <div className="min-w-0 flex-[1_1_400px]">
          <p className="mb-[22px] text-[19px] leading-normal text-fg-muted">
            An open-source SQL client that runs in your browser. Ask AI for a query, copy tables from one kind of database
            to another, and see why a query is slow.
          </p>
          <div className="flex flex-wrap gap-3">
            <a href={TRY_DEMO_URL} className={primaryLink}>Try the demo</a>
            <a href="#run" className={secondaryLink}>Run it yourself</a>
          </div>
          <p className="mt-3.5 text-[15px] text-fg-muted">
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
            {FERRETDB_NOTE}
          </p>
        </div>
      </section>

      <SupportedDatabases />
      <StartMovies />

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

      <StartFeatures />
      <RunItYourself />

      <section className="bg-panel-blue text-white">
        <div className={`${container} flex flex-wrap items-center justify-between gap-x-12 gap-y-6 py-[clamp(44px,5vw,76px)]`}>
          <h2 className="min-w-0 flex-[1_1_420px] text-balance text-[clamp(32px,4vw,50px)] font-bold leading-[1.08] tracking-[-0.02em]">
            Try it on a sample database now
          </h2>
          <div className="flex flex-wrap gap-3">
            <a href={TRY_DEMO_URL} className={`${largeLink} bg-white text-[#1e3a8a] ${focusOutlineOnPanel}`}>Try the demo</a>
            <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={`${largeLink} border border-white ${focusOutlineOnPanel}`}>
              View on GitHub
            </a>
          </div>
        </div>
      </section>
    </>
  );
}

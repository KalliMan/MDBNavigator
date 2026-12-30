import { Fragment, useEffect } from "react";
import { SiGithub } from "react-icons/si";
import { Link, useSearchParams } from "react-router";
import useAuth from "../../contexts/auth/useAuth";
import { ServerType } from "../../types/serverTypeOptions";
import { countVisit } from "./countVisit";
import { demoServerNames, ferretDbNote } from "../demo/demoSamples";
import { START_PAGE_VIDEO } from "./startPageMedia";
import RunItYourself from "./RunItYourself";
import StartFeatures from "./StartFeatures";
import StartMovies from "./StartMovies";
import SupportedDatabases from "./SupportedDatabases";
import {
  container, focusOutline, focusOutlineOnPanel, largeLink, primaryLink, secondaryLink, textLink,
} from "./startPageStyles";

const GITHUB_URL = 'https://github.com/KalliMan/MDBNavigator';

const headerLink = `${textLink} gap-2`;
const footerLink = `${textLink} text-accent-strong underline`;

// "/" for anyone who isn't signed in, when the demo is on (see Root): what MDBNavigator does, shown in movies and
// pictures, for visitors who won't sign up. Open to everyone; "Try the demo" shows with a ?code=... in the link, or for
// everyone when the demo has a public invite code. The code is not checked here, only when the join form is sent
// (DemoJoinPage), so this page gives nobody a way to test codes without a CAPTCHA.
// It promises only what this server offers: without an AI service, neither its movies nor a word about the assistant.
// Images and video are served by the app itself: the Content Security Policy allows no other source.
export default function StartPage() {
  const { settings } = useAuth();
  const [searchParams] = useSearchParams();
  const code = searchParams.get('code')?.trim() || null;
  const canJoin = !!(code ?? settings?.demo?.publicInviteCode);
  const minutes = settings?.demo?.sessionMinutes ?? 10;
  const servers = demoServerNames(settings?.demo);
  const note = ferretDbNote(settings?.demo);
  const hasAssistant = !!settings?.assistant;
  const joinPath = code ? `/demo?code=${encodeURIComponent(code)}` : '/demo';
  // A guest can review a copy only with a second SQL server among the samples.
  const canReviewCopy = !!settings?.demo?.otherSamples.some(sample => sample.serverType !== ServerType.MongoDB);

  useEffect(countVisit, []);

  return (
    // The app's own 14 px are too small for a page that is read.
    <div className="min-h-screen overflow-x-clip bg-canvas text-[17px] leading-[1.55] text-fg">
      <header className={`${container} flex flex-wrap items-center gap-x-7 gap-y-2 py-3.5`}>
        <a href="#top" className={`flex min-h-11 items-center gap-2.5 text-[19px] font-semibold ${focusOutline}`}>
          <img src="/icon.svg" alt="" className="size-[34px]" />
          MDB Navigator
        </a>
        {/* Plain links within the page: the browser keeps ?code= in the address. */}
        <nav aria-label="Page" className="flex grow flex-wrap gap-x-6 text-base max-[700px]:order-3 max-[700px]:basis-full max-[700px]:gap-x-4">
          <a href="#features" className={headerLink}>Features</a>
          {START_PAGE_VIDEO && <a href="#tour" className={headerLink}>Video</a>}
          <a href="#run" className={headerLink}>Run it yourself</a>
          <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={headerLink}>
            <SiGithub aria-hidden="true" size={18} />
            GitHub
          </a>
        </nav>
        <div className="ml-auto flex items-center gap-5 text-base">
          <Link to="/login" className={textLink}>Sign in</Link>
          {canJoin && (
            <Link to={joinPath} className={`inline-flex min-h-11 items-center rounded bg-accent px-[18px] font-semibold text-on-accent hover:bg-accent-hover max-[700px]:hidden ${focusOutline}`}>
              Try the demo
            </Link>
          )}
        </div>
      </header>

      <main id="top">
        <section className={`${container} flex flex-wrap items-end gap-x-16 gap-y-6 pt-[clamp(24px,3.4vw,44px)] pb-8`}>
          <h1 className="min-w-0 flex-[1_1_480px] text-balance text-[clamp(36px,4.9vw,62px)] font-bold leading-[1.05] tracking-[-0.025em]">
            <span className="block">Multiple databases.</span>{' '}
            <span className="block">One browser tab.</span>
          </h1>
          <div className="min-w-0 flex-[1_1_400px]">
            <p className="mb-[22px] text-[19px] leading-normal text-fg-muted">
              {hasAssistant
                ? 'An open-source SQL client that runs in your browser. Ask AI for a query, copy tables from one kind of database to another, and see why a query is slow.'
                : 'An open-source SQL client that runs in your browser. Copy tables from one kind of database to another, and see why a query is slow.'}
            </p>
            <div className="flex flex-wrap gap-3">
              {canJoin && <Link to={joinPath} className={primaryLink}>Try the demo</Link>}
              <a href="#run" className={secondaryLink}>Run it yourself</a>
            </div>
            {canJoin ? (
              <p className="mt-3.5 text-[15px] text-fg-muted">
                {/* The servers' names in the page's own text colour: in the muted line they were easy to miss. */}
                Free: a {minutes}-minute session with {servers.length > 1 ? 'sample databases on ' : 'a sample database on '}
                {servers.map((name, index) => (
                  <Fragment key={name}>
                    {index > 0 && (index === servers.length - 1 ? ' and ' : ', ')}
                    <strong className="font-semibold text-fg">{name}</strong>
                  </Fragment>
                ))}
                . You get a sign-in link by email.
                {note && <><br />{note}</>}
              </p>
            ) : (
              <p className="mt-3.5 text-[15px] text-fg-muted">The demo is by invitation: open the link you were given.</p>
            )}
          </div>
        </section>

        <SupportedDatabases />
        <StartMovies hasAssistant={hasAssistant} />

        {START_PAGE_VIDEO && (
          <section id="tour" className="scroll-mt-4 bg-chrome">
            <div className="mx-auto w-full max-w-[1400px] px-5 py-[clamp(40px,5vw,72px)]">
              <div className="mx-auto mb-6 flex max-w-[1200px] flex-wrap items-baseline justify-between gap-x-10 gap-y-2">
                <h2 className="text-[clamp(30px,3.4vw,44px)] font-bold leading-[1.1] tracking-[-0.015em]">See it work in two minutes</h2>
                <p className="max-w-[560px] text-fg-muted">
                  PostgreSQL, MS SQL Server and MariaDB in one window: a query, its plan, a million rows streaming in, a
                  CSV import and a table copy. No sound.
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
        )}

        <StartFeatures hasAssistant={hasAssistant} canReviewCopy={canReviewCopy} />
        <RunItYourself hasAssistant={hasAssistant} />

        <section className="bg-panel-blue text-white">
          <div className={`${container} flex flex-wrap items-center justify-between gap-x-12 gap-y-6 py-[clamp(44px,5vw,76px)]`}>
            <h2 className="min-w-0 flex-[1_1_420px] text-balance text-[clamp(32px,4vw,50px)] font-bold leading-[1.08] tracking-[-0.02em]">
              {canJoin ? 'Try it on a sample database now' : 'Run it on your own databases'}
            </h2>
            <div className="flex flex-wrap gap-3">
              {canJoin ? (
                <Link to={joinPath} className={`${largeLink} bg-white text-[#1e3a8a] ${focusOutlineOnPanel}`}>Try the demo</Link>
              ) : (
                <a href="#run" className={`${largeLink} bg-white text-[#1e3a8a] ${focusOutlineOnPanel}`}>Run it yourself</a>
              )}
              <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={`${largeLink} border border-white ${focusOutlineOnPanel}`}>
                View on GitHub
              </a>
            </div>
          </div>
        </section>
      </main>

      <footer className={`${container} flex flex-wrap items-center gap-x-7 gap-y-1 pt-6 pb-8 text-[15px] text-fg-muted`}>
        <span>MDB Navigator, open source</span>
        <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={footerLink}>GitHub</a>
        <Link to="/contact" className={footerLink}>Contact me</Link>
        <Link to="/demo/sign-in" className={footerLink}>Get a new sign-in link</Link>
        <span>Visits are counted per day, without cookies and without storing addresses.</span>
      </footer>
    </div>
  );
}

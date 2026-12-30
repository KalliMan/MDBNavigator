import { Fragment, useEffect } from "react";
import { SiGithub } from "react-icons/si";
import { Link, useSearchParams } from "react-router";
import useAuth from "../../contexts/auth/useAuth";
import { countVisit } from "./countVisit";
import { demoServerNames, ferretDbNote } from "../demo/demoSamples";
import { container, primaryLink, secondaryLink, textLink } from "./startPageStyles";

const GITHUB_URL = 'https://github.com/KalliMan/MDBNavigator';
// What MDB Navigator does is told on the website (website/ in the repository), a site of its own.
const WEBSITE_URL = 'https://mdbnavigator.com/';

const footerLink = `${textLink} text-accent-strong underline`;

// "/" for anyone who isn't signed in, when the demo is on (see Root): a small page with the way into the demo, for those
// who come with an invite link. Open to everyone; "Try the demo" shows with a ?code=... in the link, or for everyone
// when the demo has a public invite code. The code is not checked here, only when the join form is sent
// (DemoJoinPage), so this page gives nobody a way to test codes without a CAPTCHA.
// The picture is served by the app itself: the Content Security Policy allows no other source.
export default function StartPage() {
  const { settings } = useAuth();
  const [searchParams] = useSearchParams();
  const code = searchParams.get('code')?.trim() || null;
  const canJoin = !!(code ?? settings?.demo?.publicInviteCode);
  const minutes = settings?.demo?.sessionMinutes ?? 10;
  const servers = demoServerNames(settings?.demo);
  const note = ferretDbNote(settings?.demo);
  const joinPath = code ? `/demo?code=${encodeURIComponent(code)}` : '/demo';

  useEffect(countVisit, []);

  return (
    // The app's own 14 px are too small for a page that is read.
    <div className="min-h-screen overflow-x-clip bg-canvas text-[17px] leading-[1.55] text-fg">
      <header className={`${container} flex flex-wrap items-center justify-between gap-x-7 gap-y-2 py-3.5`}>
        <span className="flex min-h-11 items-center gap-2.5 text-[19px] font-semibold">
          <img src="/icon.svg" alt="" className="size-[34px]" />
          MDB Navigator
        </span>
        <div className="ml-auto flex items-center gap-5 text-base">
          <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={`${textLink} gap-2`}>
            <SiGithub aria-hidden="true" size={18} />
            GitHub
          </a>
          <Link to="/login" className={textLink}>Sign in</Link>
        </div>
      </header>

      <main>
        <section className={`${container} flex flex-wrap items-end gap-x-16 gap-y-6 pt-[clamp(24px,3.4vw,44px)] pb-8`}>
          <h1 className="min-w-0 flex-[1_1_480px] text-balance text-[clamp(36px,4.9vw,62px)] font-bold leading-[1.05] tracking-[-0.025em]">
            {canJoin ? 'Try MDB Navigator on sample databases' : 'The MDB Navigator demo'}
          </h1>
          <div className="min-w-0 flex-[1_1_400px]">
            <p className="mb-[22px] text-[19px] leading-normal text-fg-muted">
              An open-source SQL client that runs in your browser.
            </p>
            <div className="flex flex-wrap gap-3">
              {canJoin && <Link to={joinPath} className={primaryLink}>Try the demo</Link>}
              {/* A new tab, so the invite link stays open. */}
              <a href={WEBSITE_URL} target="_blank" rel="noopener noreferrer" className={secondaryLink}>See what it does</a>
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

        <div className={`${container} pb-8`}>
          <img
            src="/start/app.png"
            width={2560}
            height={1280}
            alt="MDB Navigator with the sample database's tables, a query and its result"
            className="block h-auto w-full rounded-md border border-line"
          />
        </div>
      </main>

      <footer className={`${container} flex flex-wrap items-center gap-x-7 gap-y-1 pt-6 pb-8 text-[15px] text-fg-muted`}>
        <span>MDB Navigator, open source</span>
        <a href={WEBSITE_URL} target="_blank" rel="noopener noreferrer" className={footerLink}>Website</a>
        <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={footerLink}>GitHub</a>
        <Link to="/contact" className={footerLink}>Contact me</Link>
        <Link to="/demo/sign-in" className={footerLink}>Get a new sign-in link</Link>
        <span>Visits are counted per day, without cookies and without storing addresses.</span>
      </footer>
    </div>
  );
}

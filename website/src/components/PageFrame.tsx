import { SiGithub } from 'react-icons/si';
import { CONTACT_URL, GITHUB_URL, GUIDES, NEW_LINK_URL } from '../site';
import { container, focusOutline, textLink, wideContainer } from './startPageStyles';

const headerLink = `${textLink} gap-2`;
const footerLink = `${textLink} text-accent-strong underline`;

interface PageFrameProps {
  wideHeader?: boolean;   // the header as wide as the front page's first section, so the logo stands above its text
  current?: 'databases' | 'move';   // which of the header's links leads to this page or the pages under it
}

// The header's link to the page one is on.
const currentLink = (isCurrent: boolean) => isCurrent ? `${headerLink} font-semibold` : headerLink;

// The header and footer around every page.
export default function PageFrame({ wideHeader = false, current, children }: React.PropsWithChildren<PageFrameProps>) {
  return (
    // The app's own 14 px are too small for a page that is read.
    <div className="min-h-screen overflow-x-clip bg-canvas text-[17px] leading-[1.55] text-fg">
      <header className={`${wideHeader ? wideContainer : container} flex flex-wrap items-center gap-x-7 gap-y-2 py-3.5`}>
        <a href="/" className={`flex min-h-11 items-center gap-2.5 text-[19px] font-semibold ${focusOutline}`}>
          <img src="/icon.svg" alt="" className="size-[34px]" />
          MDB Navigator
        </a>
        <nav aria-label="Page" className="flex grow flex-wrap gap-x-6 text-base max-[700px]:order-3 max-[700px]:basis-full max-[700px]:gap-x-4">
          <a href="/features/" className={headerLink}>Features</a>
          <a href="/databases/" aria-current={current === 'databases' ? 'page' : undefined} className={currentLink(current === 'databases')}>Databases</a>
          <a href="/copy-tables/" aria-current={current === 'move' ? 'page' : undefined} className={currentLink(current === 'move')}>Move data</a>
          <a href="/#tour" className={headerLink}>Video</a>
          <a href="/#run" className={headerLink}>Run it yourself</a>
          <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={headerLink}>
            <SiGithub aria-hidden="true" size={18} />
            GitHub
          </a>
        </nav>
      </header>

      <main id="top">{children}</main>

      <footer className={`${container} pt-6 pb-8 text-[15px] text-fg-muted`}>
        <nav aria-label="Guides" className="mb-3 flex flex-wrap items-center gap-x-7 gap-y-1 border-b border-line pb-3">
          <span className="font-semibold text-fg">Guides</span>
          {GUIDES.map(({ path, title }) => <a key={path} href={path} className={footerLink}>{title}</a>)}
        </nav>
        <div className="flex flex-wrap items-center gap-x-7 gap-y-1">
          <span>MDB Navigator, open source</span>
          <a href={GITHUB_URL} target="_blank" rel="noopener noreferrer" className={footerLink}>GitHub</a>
          <a href={CONTACT_URL} className={footerLink}>Contact me</a>
          <a href={NEW_LINK_URL} className={footerLink}>Get a new sign-in link</a>
          <span>This site sets no cookies. GitHub hosts it and logs visitors' addresses for security.</span>
        </div>
      </footer>
    </div>
  );
}

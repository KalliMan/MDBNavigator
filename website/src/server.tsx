// What the build starts with (prerender.mjs): each page's <head> and body as text.
import { StrictMode } from 'react';
import { renderToString } from 'react-dom/server';
import { PAGES, NOT_FOUND, type SitePage } from './pages';

export const SITE = 'https://mdbnavigator.com';
// The picture of a link preview. Its address must be absolute.
const PICTURE = `${SITE}/start/app.png`;

function Head({ page }: { page: SitePage }) {
  const url = SITE + page.path;
  return (
    <>
      <title>{page.title}</title>
      <meta name="description" content={page.description} />
      {page !== NOT_FOUND && <link rel="canonical" href={url} />}
      {/* Open Graph and Twitter tags give a LinkedIn or X post a title, text and picture. */}
      <meta property="og:type" content="website" />
      <meta property="og:site_name" content="MDB Navigator" />
      <meta property="og:title" content={page.title} />
      <meta property="og:description" content={page.description} />
      <meta property="og:url" content={url} />
      <meta property="og:image" content={PICTURE} />
      <meta property="og:image:width" content="2560" />
      <meta property="og:image:height" content="1280" />
      <meta property="og:image:alt" content="MDB Navigator showing a SQL query and its results" />
      <meta name="twitter:card" content="summary_large_image" />
      {/* A data block: the browser never runs it. Our own constant, never anything from outside. */}
      {page.structuredData && (
        <script type="application/ld+json" dangerouslySetInnerHTML={{ __html: JSON.stringify(page.structuredData) }} />
      )}
    </>
  );
}

export function renderPages(): { path: string; listed: boolean; head: string; body: string }[] {
  return PAGES.map(page => ({
    path: page.path,
    listed: page.listed,
    head: renderToString(<Head page={page} />),
    // Inside StrictMode as in client.tsx, so that the browser builds the same tree.
    body: renderToString(<StrictMode>{page.element}</StrictMode>),
  }));
}

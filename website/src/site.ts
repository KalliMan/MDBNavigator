export const GITHUB_URL = 'https://github.com/KalliMan/MDBNavigator';
export const DEMO_URL = 'https://demo.mdbnavigator.com';
// The invite form. Without a code in the address the demo uses its public one (MDBNAV_DEMO_CODE_WEBSITE), so these
// visitors count as "Website".
export const TRY_DEMO_URL = `${DEMO_URL}/demo`;
export const CONTACT_URL = `${DEMO_URL}/contact`;
export const NEW_LINK_URL = `${DEMO_URL}/demo/sign-in`;
// What the live demo offers (COMPOSE_PROFILES on its server, docs/hosting.md). The app asks its server; this page can't.
export const DEMO_MINUTES = 10;
export const DEMO_SERVERS = ['PostgreSQL', 'SQL Server', 'MySQL / MariaDB', 'FerretDB'];
// The guides in every page's footer. The first is a React page (pages.tsx); the others are the topic pages, finished HTML
// in public/, one folder each (docs/plans/0.5i-topic-pages.md). The titles are their headings. A page that is missing
// here fails tools/a11y-scan/check-website.mjs, because nothing would link to it.
export const GUIDES = [
  { path: '/copy-tables-step-by-step/', title: 'Copy tables between databases, step by step' },
  { path: '/copy-tables-sql-server-to-postgresql/', title: 'Copy tables from SQL Server to PostgreSQL' },
  { path: '/convert-t-sql-procedure-to-postgresql/', title: 'Convert a T-SQL procedure to PostgreSQL' },
  { path: '/sql-server-client-browser-mac-linux/', title: 'SQL Server client in the browser, for Mac and Linux' },
  { path: '/ferretdb-gui/', title: 'A GUI for FerretDB' },
];

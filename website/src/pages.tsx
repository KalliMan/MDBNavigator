import type { ReactElement } from 'react';
import PageFrame from './components/PageFrame';
import { DATABASES, databasePath } from './databases';
import CopyTablesGuidePage from './pages/CopyTablesGuidePage';
import DatabasePage from './pages/DatabasePage';
import DatabasesPage from './pages/DatabasesPage';
import FeaturesPage from './pages/FeaturesPage';
import HomePage from './pages/HomePage';
import MovingDataPage from './pages/MovingDataPage';
import NotFoundPage from './pages/NotFoundPage';

export interface SitePage {
  path: string;              // '/' or '/copy-tables/' (GitHub Pages serves /name/ from name/index.html), or '/404.html'
  title: string;
  description: string;
  listed: boolean;           // in the sitemap
  structuredData?: object;   // schema.org, for search engines
  element: ReactElement;
}

const HOME_DESCRIPTION = 'Open-source database navigator in your browser for PostgreSQL, SQL Server, MySQL, MariaDB, Oracle, SQLite and MongoDB: run queries, copy tables, AI assistant.';

// Tells search engines plainly what MDB Navigator is, so its name isn't taken for a typo of a similar one.
// featureList names each feature by itself: search engines' AI answers said the app had no MongoDB support and no AI
// assistant, when those were only in the README. Add a feature here when the README gets one.
const APPLICATION = {
  '@context': 'https://schema.org',
  '@type': 'WebApplication',
  name: 'MDB Navigator',
  alternateName: 'MDBNavigator',
  description: 'Open-source database navigator and SQL client that runs in the web browser: connect to PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle, SQLite or MongoDB, browse databases, run queries with results that stream in while the query runs, let the AI assistant write, explain and fix queries, and copy tables from one SQL database type to another. Nothing to install.',
  featureList: [
    'Query results that stream in while the query runs, with cancel',
    'AI assistant that writes, explains and fixes SQL queries and MongoDB commands',
    "Autocomplete with the connected database's own tables and columns",
    'ER diagram built from the foreign keys',
    'Query plan viewer for Explain and Explain Analyze',
    'Copy tables between PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle and SQLite, with a review first',
    'Convert procedures, functions and views to another database type with AI, with a review first',
    'Edit table data, with a review of the changes',
    'Import CSV and Excel files',
    'Export results as CSV, JSON or Excel',
    'MongoDB and FerretDB: mongosh commands, with the documents in a grid',
    'Oracle Database: SQL and PL/SQL, packages in the tree, and the output of DBMS_OUTPUT',
    'Server activity: sessions, locks and table sizes',
    'Saved connections, saved queries and query history',
  ],
  url: 'https://mdbnavigator.com/',
  image: 'https://mdbnavigator.com/start/app.png',
  applicationCategory: 'DeveloperApplication',
  operatingSystem: 'Any (web browser)',
  browserRequirements: 'Requires JavaScript',
  isAccessibleForFree: true,
  license: 'https://www.apache.org/licenses/LICENSE-2.0',
  sameAs: ['https://github.com/KalliMan/MDBNavigator'],
};

const HOME: SitePage = {
  path: '/',
  title: 'MDB Navigator: open-source SQL client in your browser',
  description: HOME_DESCRIPTION,
  listed: true,
  structuredData: APPLICATION,
  element: <PageFrame wideHeader><HomePage /></PageFrame>,
};

const FEATURES: SitePage = {
  path: '/features/',
  title: 'Features: MDB Navigator, SQL client in your browser',
  description: 'What MDB Navigator does: table copies between databases, query plans, ER diagrams, autocomplete, data editing, CSV and Excel import, and an AI assistant.',
  listed: true,
  element: <PageFrame><FeaturesPage /></PageFrame>,
};

const DATABASES_OVERVIEW: SitePage = {
  path: '/databases/',
  title: 'Databases it works with: MDB Navigator',
  description: 'Compare what MDB Navigator does with PostgreSQL, SQL Server, MySQL, MariaDB, Oracle, SQLite and MongoDB today, and what is still to come.',
  listed: true,
  element: <PageFrame current="databases"><DatabasesPage /></PageFrame>,
};

const DATABASE_PAGES: SitePage[] = DATABASES.map(database => ({
  path: databasePath(database.id),
  title: database.title,
  description: database.description,
  listed: true,
  element: <PageFrame current="databases"><DatabasePage database={database} /></PageFrame>,
}));

const MOVING_DATA: SitePage = {
  path: '/copy-tables/',
  title: 'Move data between databases: MDB Navigator',
  description: 'How MDB Navigator moves tables, views and procedures between PostgreSQL, SQL Server, MySQL, MariaDB, Oracle and SQLite, what works today and what is missing.',
  listed: true,
  element: <PageFrame current="move"><MovingDataPage /></PageFrame>,
};

const COPY_TABLES_GUIDE: SitePage = {
  path: '/copy-tables-step-by-step/',
  title: 'Copy tables between databases, step by step',
  description: 'How to copy tables between PostgreSQL, SQL Server, MySQL, MariaDB, Oracle and SQLite: the steps, what a new table gets, and what doesn\'t come along.',
  listed: true,
  element: <PageFrame current="move"><CopyTablesGuidePage /></PageFrame>,
};

export const NOT_FOUND: SitePage = {
  path: '/404.html',
  title: 'Page not found: MDB Navigator',
  description: HOME_DESCRIPTION,
  listed: false,
  element: <PageFrame><NotFoundPage /></PageFrame>,
};

export const PAGES: readonly SitePage[] = [HOME, FEATURES, DATABASES_OVERVIEW, ...DATABASE_PAGES, MOVING_DATA, COPY_TABLES_GUIDE, NOT_FOUND];

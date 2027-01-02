import { ORACLE_PICTURE } from './startPageMedia';
import { container, focusOutline, sectionHeading } from './startPageStyles';

// The pictures were taken as a demo guest on the sample database, so they show what a visitor gets (and no one's own
// servers or email). The demo has no Oracle: its picture (ORACLE_PICTURE) is from a sample database on one PC, with a
// made-up account. width/height are the files' pixel sizes (2x screenshots); they reserve the space before the image
// loads.
const PLAN = {
  src: '/start/plan.png', width: 2492, height: 620,
  alt: 'A query plan as a tree, with estimated and actual rows, the time of each step and its share',
};
const DIAGRAM = {
  src: '/start/diagram.png', width: 1852, height: 1056,
  alt: 'A diagram of the sample database: tables with their columns, and foreign keys as lines',
};
const AUTOCOMPLETE = {
  src: '/start/autocomplete.png', width: 1470, height: 640,
  alt: 'Autocomplete listing the columns of the film table',
};

// What a copy does with the types of one of the sample's tables.
const COLUMNS = [
  ['customer_id', 'integer', 'int'],
  ['first_name', 'text', 'nvarchar(max)'],
  ['activebool', 'boolean', 'bit'],
  ['create_date', 'date', 'date'],
  ['last_update', 'timestamptz', 'datetimeoffset(6)'],
];

const EVERYDAY = [
  { title: 'Streamed results', text: 'The first of a million rows show at once. Stop at any time.' },
  { title: 'Edit data', text: 'Change rows in a grid and review the statements before they run.' },
  { title: 'Import and export', text: 'CSV and Excel into a table. Results out as CSV, JSON or Excel.' },
  { title: 'MongoDB documents', text: 'Write mongosh commands and read the documents in the same grid.' },
  { title: 'SQLite files', text: 'Name a folder, and each file in it opens like a database.' },
  { title: 'Server activity', text: 'Who is running what, who blocks whom, and the largest tables.' },
  { title: 'History', text: 'Your last 200 runs are kept in your browser, ready to open again.' },
  { title: 'Saved queries', text: 'Save a query by name and find it on any computer you sign in from.' },
];

const sectionSpace = 'py-[clamp(48px,6vw,88px)]';
const sideBySide = `flex items-center gap-x-[72px] gap-y-8 ${sectionSpace}`;
const textColumn = 'min-w-0 flex-[1_1_340px]';
const pictureColumn = 'min-w-0 flex-[1.35_1_420px] rounded-md';
const picturePadding = 'p-[clamp(10px,2.6vw,32px)]';
const headCell = 'border-b border-line bg-surface px-[clamp(6px,1.2vw,14px)] py-3 font-semibold';
const cell = 'border-b border-line-subtle px-[clamp(6px,1.2vw,14px)] py-[11px] group-last:border-b-0';

function Picture({ src, width, height, alt }: typeof PLAN) {
  return <img src={src} width={width} height={height} alt={alt} loading="lazy" className="block h-auto w-full rounded" />;
}

export default function StartFeatures() {
  return (
    <>
      <div className={container}>
        <section id="copy-tables" className={`${sideBySide} scroll-mt-4 flex-wrap`}>
          <div className={textColumn}>
            <h2 className={`${sectionHeading} mb-3.5`}>Change database, keep your tables</h2>
            <p className="mb-3.5 text-fg-muted">
              Copy one table or many between PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle and SQLite. Before
              anything is written, a review shows each column's new type and names what would be lost.
            </p>
            <p className="mb-3.5 text-fg-muted">
              Procedures, functions and views can move too. The AI assistant rewrites them for the new database, and
              you check the result first.
            </p>
            <p className="mb-3.5">
              <a href="/copy-tables/" className={`font-medium text-accent-strong underline ${focusOutline}`}>Learn how it works</a>
            </p>
            <p className="text-[15px] text-fg-muted">
              In the demo you can review a copy of one table. Copying runs in your own installation.
            </p>
          </div>
          <div className={`${pictureColumn} bg-panel-navy p-[clamp(14px,2.6vw,32px)]`}>
            <table className="w-full border-separate border-spacing-0 overflow-clip rounded bg-canvas text-left text-[clamp(13px,3.5vw,15px)]">
              <thead>
                <tr>
                  <th scope="col" className={`${headCell} w-[30%]`}>customer</th>
                  <th scope="col" className={`${headCell} w-[30%]`}>PostgreSQL</th>
                  <th scope="col" className={`${headCell} w-[40%]`}>MS SQL Server</th>
                </tr>
              </thead>
              <tbody>
                {COLUMNS.map(([name, from, to]) => (
                  <tr key={name} className="group">
                    <th scope="row" className={`${cell} font-semibold`}>{name}</th>
                    <td className={cell}>{from}</td>
                    <td className={cell}>{to}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>

        <section id="query-plan" className={`scroll-mt-4 border-t border-line ${sectionSpace}`}>
          <div className="mb-7 flex flex-wrap items-end gap-x-[72px] gap-y-3.5">
            <h2 className={`${sectionHeading} flex-[1_1_340px]`}>Find the step that makes a query slow</h2>
            <p className="flex-[1.35_1_420px] text-fg-muted">
              The query plan is a tree with real times, and the expensive steps and wrong row estimates are marked. Ask AI
              about the plan, and it names the costly step and what could help, such as an index.
            </p>
          </div>
          <div className={`rounded-md bg-panel-blue ${picturePadding}`}>
            <Picture {...PLAN} />
          </div>
        </section>

        {/* wrap-reverse: on a narrow screen the text stays above its picture. */}
        <section id="diagram" className={`${sideBySide} scroll-mt-4 flex-wrap-reverse border-t border-line`}>
          <div className={`${pictureColumn} bg-panel-violet ${picturePadding}`}>
            <Picture {...DIAGRAM} />
          </div>
          <div className={textColumn}>
            <h2 className={`${sectionHeading} mb-3.5`}>See how the tables fit together</h2>
            <p className="text-fg-muted">
              One click draws a database's tables and foreign keys, already laid out. Zoom, drag the tables around, and
              click one to light up its relations.
            </p>
          </div>
        </section>

        <section id="autocomplete" className={`${sideBySide} scroll-mt-4 flex-wrap border-t border-line`}>
          <div className={textColumn}>
            <h2 className={`${sectionHeading} mb-3.5`}>Write SQL without looking up names</h2>
            <p className="text-fg-muted">
              Autocomplete knows the tables and columns of the database you are connected to. When a statement fails, the
              error is marked at its place in the editor, and the assistant can suggest a fix.
            </p>
          </div>
          <div className={`${pictureColumn} bg-panel-blue ${picturePadding}`}>
            <Picture {...AUTOCOMPLETE} />
          </div>
        </section>

        <section id="oracle" className={`${sideBySide} scroll-mt-4 flex-wrap-reverse border-t border-line`}>
          <div className={`${pictureColumn} bg-panel-teal ${picturePadding}`}>
            <Picture {...ORACLE_PICTURE} />
          </div>
          <div className={textColumn}>
            <h2 className={`${sectionHeading} mb-3.5`}>PL/SQL with its packages and output</h2>
            <p className="mb-3.5 text-fg-muted">
              Connect to Oracle 19c or later. Packages have their place in the tree, autocomplete knows what is in them,
              and the Messages tab shows what DBMS_OUTPUT prints.
            </p>
            <p className="mb-3.5">
              <a href="/databases/oracle/" className={`font-medium text-accent-strong underline ${focusOutline}`}>What works with Oracle</a>
            </p>
            <p className="text-[15px] text-fg-muted">
              The demo has no Oracle. Run your own copy to try it.
            </p>
          </div>
        </section>
      </div>

      <section className="bg-chrome">
        <div className={`${container} py-[clamp(44px,5vw,76px)]`}>
          <h2 className={`${sectionHeading} mb-8`}>And the everyday work</h2>
          <div className="grid grid-cols-[repeat(auto-fit,minmax(240px,1fr))] gap-x-10 gap-y-[30px]">
            {EVERYDAY.map(feature => (
              <div key={feature.title}>
                <h3 className="mb-1 text-lg font-semibold">{feature.title}</h3>
                <p className="text-base text-fg-muted">{feature.text}</p>
              </div>
            ))}
          </div>
        </div>
      </section>
    </>
  );
}

import TryTheDemo from '../components/TryTheDemo';
import { container, focusOutline, sectionHeading, textLink } from '../components/startPageStyles';

// The text is read line by line, so it is narrower than the page; only the picture takes the whole width.
const textWidth = 'max-w-[760px]';
const heading = `${sectionHeading} mt-12 mb-4`;
const paragraph = 'mb-3.5';
const bullets = 'mb-3.5 list-disc space-y-1.5 pl-6';
const inlineLink = `font-medium text-accent-strong underline ${focusOutline}`;
const listLink = `${textLink} text-accent-strong underline`;

// How copying tables works, for every pair of databases. The topic page about SQL Server and PostgreSQL has the full
// type table of that one pair.
export default function CopyTablesGuidePage() {
  return (
    <>
      <div className={`${container} pt-[clamp(24px,3.4vw,44px)] pb-[clamp(48px,6vw,88px)]`}>
        <div className={textWidth}>
          <h1 className="mb-4 text-balance text-[clamp(36px,4.9vw,62px)] font-bold leading-[1.05] tracking-[-0.025em]">
            Copy tables between databases, step by step
          </h1>
          <p className="mb-3.5 text-[19px] leading-normal text-fg-muted">
            How to copy one table or many, rows included, between PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle and
            SQLite, and what to know before you start.
          </p>
          <p className={paragraph}>
            The rows go through the app, so the two servers don't need to reach each other, and there are no export files
            to move around.
          </p>
          <p className={paragraph}>
            <a href="/copy-tables/" className={inlineLink}>How it works, and what is still missing</a>
          </p>

          <h2 className={heading}>Copy one table, step by step</h2>
          <ol className="mb-3.5 list-decimal space-y-1.5 pl-6">
            <li>Connect to both servers. Each one gets its own branch in the tree on the left.</li>
            <li>Open the table's menu and choose <strong>Copy Table to Another Server…</strong></li>
            <li>
              Pick the server, the database and, where there is one, the schema. Choose a new table and its name, or an
              existing table.
            </li>
            <li>
              Press <strong>Review</strong>. You see every column with its type on both servers, what is lost, and which
              values would stop the copy.
            </li>
            <li>
              Press <strong>Copy</strong>, or <strong>Open as script</strong> to change the <code>CREATE TABLE</code>{' '}
              statement in the editor first.
            </li>
          </ol>
        </div>

        <figure className="mt-8">
          <img
            src="/topics/copy-review.png"
            width={2400}
            height={1260}
            loading="lazy"
            alt="The review of a copy from SQL Server to PostgreSQL: each column with its type on both servers and remarks, and the buttons Open as script, Back and Copy"
            className="block h-auto w-full rounded-md border border-line"
          />
          <figcaption className="mt-2.5 text-[15px] text-fg-muted">
            The review of a copy from MS SQL Server to PostgreSQL. Nothing has been written at this point.
          </figcaption>
        </figure>

        <div className={textWidth}>
          <h2 className={heading}>Copy several tables at once</h2>
          <p className={paragraph}>
            <strong>Copy Tables…</strong> in a database's menu takes up to 200 tables of one schema. There are three ways:
          </p>
          <ul className={bullets}>
            <li><strong>New tables:</strong> each table is created with matching types.</li>
            <li>
              <strong>Existing tables, add the rows:</strong> columns are matched by name, and tables that others refer to
              come first.
            </li>
            <li>
              <strong>Existing tables, replace the rows:</strong> this deletes all rows of the picked tables first. If the
              copy of a table then fails, that table stays empty until you copy it again.
            </li>
          </ul>
          <p className={paragraph}>Each table is copied by itself: if one fails, the others stay.</p>

          <h2 className={heading}>What a new table gets</h2>
          <p className={paragraph}>Between two different kinds of database, a new table gets:</p>
          <ul className={bullets}>
            <li>its columns, with matching types and <code>NOT NULL</code></li>
            <li>the primary key</li>
            <li>automatic numbering, which goes on after the highest copied number</li>
          </ul>
          <p className={paragraph}>
            Defaults, indexes, foreign keys, checks and triggers don't come along. You add them afterwards.
          </p>
          <p className={paragraph}>
            From Oracle, the numbering comes along for a whole number of up to 18 digits, such as <code>NUMBER(10)</code>,
            that an identity or a sequence numbers. For a longer one, such as <code>INTEGER</code>, which has 38 digits
            in Oracle, it comes along only into MS SQL Server. It doesn't for a plain <code>NUMBER</code>, or where a
            trigger does the numbering.
          </p>

          <h2 className={heading}>When a value doesn't fit</h2>
          <p className={paragraph}>
            A value arrives exactly, or as the review says, or not at all. If the new database can't hold one, the copy
            stops and names the row, the column and the value. The copy of a table ends with all its rows or with none.
          </p>
          <p className={paragraph}>
            One case to know: to Oracle an empty text is NULL. It arrives there as NULL, and in a column that takes no NULL
            it stops the copy. The review says so.
          </p>

          <h2 className={heading}>Which databases</h2>
          <p className={paragraph}>
            Every direction between PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle and SQLite works. SQLite files are
            read-only until the administrator of your copy allows changes, so copying into one needs that setting.
            MongoDB collections can't be copied yet.
          </p>
          <p className={paragraph}>
            Columns keep their names, and so do tables unless you type another one. In Oracle, a name with small letters
            then needs double quotes in your queries, and so does a name in capitals that comes from Oracle to PostgreSQL.
          </p>

          <h2 className={heading}>Procedures, functions and views</h2>
          <p className={paragraph}>
            <strong>Convert to…</strong> in the menu of a procedure, function or view lets the AI assistant rewrite it for
            the other database. You see the new statement and a list of things to check before anything is created. It
            needs an AI service, which you add in your own copy. Oracle's packages can't be converted.
          </p>

          <h2 className={heading}>Try it</h2>
          <p className={paragraph}>
            In the demo you can review a copy of one table, but not with Oracle or SQLite, which it doesn't have. Copying runs
            in your own installation.{' '}
            <a href="/#run" className={`${inlineLink} whitespace-nowrap`}>Run it yourself</a>
          </p>

          <h2 className={heading}>More about one direction</h2>
          <ul>
            <li>
              <a href="/copy-tables-sql-server-to-postgresql/" className={listLink}>
                Copy tables from SQL Server to PostgreSQL, with the full type table
              </a>
            </li>
            <li>
              <a href="/convert-t-sql-procedure-to-postgresql/" className={listLink}>
                Convert a T-SQL procedure to PostgreSQL
              </a>
            </li>
          </ul>
        </div>
      </div>
      <TryTheDemo />
    </>
  );
}

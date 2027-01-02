import { LuArrowDown, LuArrowRight } from 'react-icons/lu';
import ScrollTable from '../components/ScrollTable';
import TextWithCode from '../components/TextWithCode';
import TryTheDemo from '../components/TryTheDemo';
import { container, sectionHeading, textLink } from '../components/startPageStyles';
import { STATUS, TYPES, TYPE_COLUMNS } from '../movingData';

const inlineLink = `${textLink} font-semibold text-accent-strong underline`;
const listLink = `${textLink} text-accent-strong underline`;
const pageHeading = `${sectionHeading} mb-4`;
const headCell = 'border-b border-line bg-surface px-3.5 py-3 align-bottom font-semibold';
const cell = 'border-b border-line-subtle px-3.5 py-[11px] align-top group-last:border-b-0';
// One class for each column of the two tables: Tailwind sees only whole names in the source.
const typeWidths = ['w-[18%]', 'w-[20%]', 'w-[20%]', 'w-[24%]', 'w-[18%]'];

const sections = [
  { id: 'steps', title: 'Copy a table' },
  { id: 'how', title: 'How types are matched' },
  { id: 'fit', title: "When a value doesn't fit" },
  { id: 'status', title: "What works and what's missing" },
];

const steps = [
  { title: 'Connect to both servers', text: 'Each one gets its own branch in the tree.' },
  { title: "Open the table's menu", text: 'Choose Copy Table to Another Server…' },
  { title: 'Say where it goes', text: 'Pick the server and database, and a new or an existing table.' },
  { title: 'Press Review', text: "See every column's new type and what would be lost. Nothing is written yet." },
  { title: 'Press Copy', text: 'Or open the CREATE TABLE statement as a script and change it first.' },
];

// A box on the navy panel. The panel is the same in both themes, so its colours are fixed.
const typeBox = 'min-w-0 flex-1 rounded-md border p-5';
const plainTypeBox = `${typeBox} border-white/40`;

const outcomes = [
  { title: 'It arrives exactly', text: 'The new type holds everything the old one did.', example: 'A whole number, a date, a text.' },
  {
    title: 'The review warns you first',
    text: 'The type shows in advance what will be lost, and you decide.',
    example: 'MySQL keeps the moment of a timestamptz, but not its time zone offset.',
  },
  {
    title: 'The copy stops',
    // Not "the table stays as it was": Replace the rows deletes the old rows before it copies.
    text: "One value can't be stored. You see its row and column, and none of the rows are written. With Replace the rows, the table is left empty.",
    example: "MySQL's date 0000-00-00, which other databases don't have.",
  },
];

const guides = [
  { path: '/copy-tables-step-by-step/', title: 'Copy tables between databases, step by step' },
  { path: '/copy-tables-sql-server-to-postgresql/', title: 'Copy tables from SQL Server to PostgreSQL, with the full type table' },
  { path: '/convert-t-sql-procedure-to-postgresql/', title: 'Convert a T-SQL procedure to PostgreSQL' },
];

function TypeArrow() {
  return (
    <div aria-hidden="true" className="flex-none self-center">
      <LuArrowRight size={22} className="max-[700px]:hidden" />
      <LuArrowDown size={22} className="hidden max-[700px]:block" />
    </div>
  );
}

// How data moves between databases, what works and what is missing. The tutorial is CopyTablesGuidePage.
export default function MovingDataPage() {
  return (
    <>
      <div className={`${container} pt-[clamp(24px,3.4vw,44px)] pb-[clamp(44px,5vw,76px)]`}>
        <h1 className="mb-4 text-balance text-[clamp(36px,4.9vw,62px)] font-bold leading-[1.05] tracking-[-0.025em]">
          Change database, keep your tables
        </h1>
        <p className="max-w-[760px] text-[19px] leading-normal text-fg-muted">
          How MDB Navigator moves tables, views and procedures between PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle
          and SQLite: how it works, what it can do today, and what is still missing.
        </p>
        <nav aria-label="On this page" className="mt-5 flex flex-wrap gap-x-7">
          {sections.map(({ id, title }) => <a key={id} href={`#${id}`} className={listLink}>{title}</a>)}
        </nav>

        <section id="steps" className="mt-8 grid scroll-mt-4 grid-cols-[minmax(0,3fr)_minmax(0,4fr)] items-start gap-x-14 gap-y-8 max-[900px]:grid-cols-1">
          <div>
            <h2 className={pageHeading}>Copy a table in five steps</h2>
            {/* The numbers are drawn in circles. Safari drops a list without markers unless its role is said. */}
            {/* eslint-disable-next-line jsx-a11y/no-redundant-roles -- see above */}
            <ol role="list" className="flex list-none flex-col gap-4">
              {steps.map(({ title, text }, index) => (
                <li key={title} className="flex gap-4">
                  <span aria-hidden="true" className="flex size-8 flex-none items-center justify-center rounded-full bg-panel-blue text-base font-bold text-white">
                    {index + 1}
                  </span>
                  <span className="min-w-0">
                    <strong className="block font-semibold">{title}</strong>
                    {text}
                  </span>
                </li>
              ))}
            </ol>
            <a href="/copy-tables-step-by-step/" className={`${inlineLink} mt-4`}>Read the full step-by-step guide</a>
          </div>
          <figure>
            <img
              src="/topics/copy-review.png"
              width={2400}
              height={1260}
              loading="lazy"
              alt="The review of a copy from SQL Server to PostgreSQL: each column with its type on both servers and remarks, and the buttons Open as script, Back and Copy"
              className="block h-auto w-full rounded-md border border-line"
            />
            <figcaption className="mt-2.5 text-[15px] text-fg-muted">The review of a copy from MS SQL Server to PostgreSQL.</figcaption>
          </figure>
        </section>
      </div>

      <section id="how" className="scroll-mt-4 bg-panel-navy text-white">
        <div className={`${container} py-[clamp(44px,5vw,76px)]`}>
          <h2 className={pageHeading}>One common language in the middle</h2>
          <p className="max-w-[760px]">
            There is no separate translation for each pair of databases. Each one knows how to read its tables into a small
            set of shared types, and how to write them from it. So all 20 directions follow the same rules.
          </p>
          <div className="mt-7 flex items-stretch gap-5 max-[700px]:flex-col max-[700px]:gap-3">
            <div className={plainTypeBox}>
              <p className="text-[15px]">In MS SQL Server</p>
              <p className="my-1 font-mono text-[19px] font-bold">money</p>
              <p className="text-[15px]">The type in the old table</p>
            </div>
            <TypeArrow />
            <div className={`${typeBox} border-white bg-white text-[#1f2328]`}>
              <p className="text-[15px] text-[#5b6470]">Shared type</p>
              <p className="my-1 text-[19px] font-semibold">Exact number</p>
              <p className="text-[15px] text-[#5b6470]">19 digits, 4 after the point</p>
            </div>
            <TypeArrow />
            <div className={plainTypeBox}>
              <p className="text-[15px]">In Oracle</p>
              <p className="my-1 font-mono text-[19px] font-bold">NUMBER(19,4)</p>
              <p className="text-[15px]">The type in the new table</p>
            </div>
          </div>
        </div>
      </section>

      <div className={`${container} pt-[clamp(40px,5vw,64px)] pb-[clamp(44px,5vw,76px)]`}>
        <h2 className={`${sectionHeading} mb-2`}>What a PostgreSQL column becomes</h2>
        <p className="mb-4 max-w-[760px]">
          A few common types. A type the other database doesn't have travels as text, and the review says so.
        </p>
        <ScrollTable label="PostgreSQL types in the other databases" minWidth="min-w-[960px]">
          <thead>
            <tr>
              {TYPE_COLUMNS.map((name, index) => (
                <th key={name} scope="col" className={`${headCell} ${typeWidths[index]}`}>{name}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {TYPES.map(([from, ...to]) => (
              <tr key={from} className="group">
                <th scope="row" className={`${cell} font-semibold`}><TextWithCode text={from} /></th>
                {to.map((value, index) => (
                  <td key={TYPE_COLUMNS[index + 1]} className={cell}><TextWithCode text={value} /></td>
                ))}
              </tr>
            ))}
          </tbody>
        </ScrollTable>

        <section id="fit" className="mt-14 scroll-mt-4">
          <h2 className={`${sectionHeading} mb-2`}>When a value doesn't fit</h2>
          <p className="mb-4">Nothing changes silently. One of three things happens:</p>
          <div className="grid grid-cols-[repeat(auto-fit,minmax(min(100%,300px),1fr))] gap-x-10 gap-y-8">
            {outcomes.map(({ title, text, example }) => (
              <div key={title} className="border-t-[3px] border-accent pt-4">
                <h3 className="mb-1.5 text-xl font-bold">{title}</h3>
                <p className="mb-2 text-base">{text}</p>
                <p className="text-[15px] text-fg-muted">{example}</p>
              </div>
            ))}
          </div>
        </section>

        <section id="status" className="mt-14 scroll-mt-4">
          <h2 className={`${sectionHeading} mb-2`}>What works today, and what is still to come</h2>
          <p className="mb-4 max-w-[760px]">
            The last column is a list without dates. An empty cell means that nothing more is on it.
          </p>
          <ScrollTable label="What can be moved today and what is still to come" minWidth="min-w-[820px]">
            <thead>
              <tr>
                <th scope="col" className={`${headCell} w-[28%]`}>What</th>
                <th scope="col" className={`${headCell} w-[42%]`}>Today</th>
                <th scope="col" className={`${headCell} w-[30%]`}>Still to come</th>
              </tr>
            </thead>
            <tbody>
              {STATUS.map(({ what, today, later }) => (
                <tr key={what} className="group">
                  <th scope="row" className={`${cell} font-semibold`}><TextWithCode text={what} /></th>
                  <td className={cell}><TextWithCode text={today} /></td>
                  {later
                    ? <td className={`${cell} bg-accent/10 font-semibold text-accent-strong`}><TextWithCode text={later} /></td>
                    // "relative" holds the hidden text inside the cell: without it, it sticks out of a narrow page.
                    : <td className={`${cell} relative`}><span className="sr-only">Nothing more planned</span></td>}
                </tr>
              ))}
            </tbody>
          </ScrollTable>
        </section>

        <h2 className={`${sectionHeading} mt-14 mb-4`}>Before you start</h2>
        <ul className="flex max-w-[760px] list-disc flex-col gap-2 pl-[22px]">
          <li>The rows go through the app, so the two servers don't need to reach each other.</li>
          <li>A table arrives with all its rows or with none.</li>
          <li>SQLite files take new tables only when the administrator of your copy allows changes.</li>
          <li>Converting views and procedures needs an AI service, which you add in your own copy. Their text is sent to it.</li>
          <li>In the demo you can review a copy. Copying runs in your own installation.</li>
        </ul>

        <h2 className={`${sectionHeading} mt-14 mb-3`}>Guides</h2>
        <ul>
          {guides.map(({ path, title }) => (
            <li key={path}><a href={path} className={`${listLink} font-semibold`}>{title}</a></li>
          ))}
        </ul>
      </div>
      <TryTheDemo />
    </>
  );
}

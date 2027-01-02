import { container, focusOutline, secondaryLink, sectionHeading } from './startPageStyles';

// Only the four larger features, a sentence each: the details have pages of their own, which keeps the front page short.
const OVERVIEW = [
  {
    title: 'Change database, keep your tables',
    address: '/copy-tables/',
    text: 'Copy tables between PostgreSQL, MS SQL Server, MySQL, MariaDB, Oracle and SQLite, with a review before anything is written.',
  },
  {
    title: 'Find the step that makes a query slow',
    address: '/features/#query-plan',
    text: 'See the query plan as a tree with real times, and ask AI what could help.',
  },
  {
    title: 'See how the tables fit together',
    address: '/features/#diagram',
    text: "One click draws a database's tables and foreign keys.",
  },
  {
    title: 'Write SQL without looking up names',
    address: '/features/#autocomplete',
    text: 'Autocomplete knows your tables and columns, and errors are marked at their place.',
  },
];

export default function FeatureOverview() {
  return (
    // The id stays, so that old links to /#features still lead somewhere useful.
    <section id="features" className={`${container} scroll-mt-4 pt-[clamp(48px,6vw,88px)]`}>
      <h2 className={`${sectionHeading} mb-8`}>What it does</h2>
      <div className="mb-9 grid grid-cols-[repeat(auto-fit,minmax(240px,1fr))] gap-x-10 gap-y-[30px]">
        {OVERVIEW.map(({ title, address, text }) => (
          <div key={title}>
            <h3 className="mb-1 text-lg font-semibold">
              <a href={address} className={`text-accent-strong underline ${focusOutline}`}>{title}</a>
            </h3>
            <p className="text-base text-fg-muted">{text}</p>
          </div>
        ))}
      </div>
      <a href="/features/" className={secondaryLink}>All features</a>
    </section>
  );
}

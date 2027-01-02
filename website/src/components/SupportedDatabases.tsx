import { databasePath, type DatabaseId } from '../databases';
import DatabaseLogo from './DatabaseLogo';
import { focusOutline } from './startPageStyles';

// MySQL and MariaDB lead to the same page, as they share an entry in the connect dialog.
const DATABASES: { name: React.ComponentProps<typeof DatabaseLogo>['name']; id: DatabaseId }[] = [
  { name: 'PostgreSQL', id: 'postgresql' },
  { name: 'MS SQL Server', id: 'sql-server' },
  { name: 'MySQL', id: 'mysql' },
  { name: 'MariaDB', id: 'mysql' },
  { name: 'Oracle', id: 'oracle' },
  { name: 'SQLite', id: 'sqlite' },
  { name: 'MongoDB', id: 'mongodb' },
];

// What the app connects to, on the first screen: a small grid in the text column beside the movies. Its lines and the
// space above them are tight: with more, the text column is higher than the movie's panel in a window of 1440 pixels.
// So the link to the overview takes the list's empty eighth place rather than a line of its own.
export default function SupportedDatabases() {
  return (
    <section aria-label="Supported databases" className="mt-4 border-t border-line pt-3">
      <ul className="grid grid-cols-[repeat(auto-fit,minmax(150px,1fr))] gap-x-4 gap-y-1 text-base font-semibold">
        {DATABASES.map(({ name, id }) => (
          <li key={name} className="flex items-center">
            <a href={databasePath(id)} className={`flex items-center gap-2.5 font-semibold text-fg underline decoration-line underline-offset-4 ${focusOutline}`}>
              <DatabaseLogo name={name} small />
              {name}
            </a>
          </li>
        ))}
        <li className="flex items-center gap-2.5">
          {/* As wide as a logo, so that this link stands in line with the names. */}
          <span className="w-8 flex-none" />
          {/* It may wrap: on a narrow screen, with a font as wide as Linux's, one line is wider than its column. */}
          <a href="/databases/" className={`text-accent-strong underline ${focusOutline}`}>Compare them all</a>
        </li>
      </ul>
    </section>
  );
}

import { LuDatabase } from 'react-icons/lu';
import { SiMariadb, SiMongodb, SiMysql, SiPostgresql, SiSqlite } from 'react-icons/si';

// Each logo in its own colour on the light theme; in the dark theme all in the text's colour, because some can't be
// seen on dark grey. The set of icons has no MS SQL Server logo, and newer versions of it no Oracle logo either, so
// those two get a plain database.
const DATABASES = [
  { name: 'PostgreSQL', Icon: SiPostgresql, size: 26, color: 'text-[#336791]' },
  { name: 'MS SQL Server', Icon: LuDatabase, size: 26, color: 'text-[#b91c1c]' },
  { name: 'MySQL', Icon: SiMysql, size: 32, color: 'text-[#00618a]' },
  { name: 'MariaDB', Icon: SiMariadb, size: 30, color: 'text-[#003545]' },
  { name: 'Oracle', Icon: LuDatabase, size: 26, color: 'text-[#b45309]' },
  { name: 'SQLite', Icon: SiSqlite, size: 24, color: 'text-[#0f5c8c]' },
  { name: 'MongoDB', Icon: SiMongodb, size: 26, color: 'text-[#00684a]' },
];

// What the app connects to, on the first screen: a small grid in the text column beside the movies. Its lines and the
// space above them are tight: with more, the text column is higher than the movie's panel in a window of 1440 pixels.
export default function SupportedDatabases() {
  return (
    <section aria-label="Supported databases" className="mt-4 border-t border-line pt-3">
      <ul className="grid grid-cols-[repeat(auto-fit,minmax(150px,1fr))] gap-x-4 gap-y-1 text-base font-semibold">
        {DATABASES.map(({ name, Icon, size, color }) => (
          <li key={name} className="flex items-center gap-2.5">
            {/* The logos differ in width: in boxes of one width the names stand in a line. */}
            <span className="flex w-8 flex-none justify-center">
              <Icon aria-hidden="true" size={size} className={`${color} dark:text-fg`} />
            </span>
            {name}
          </li>
        ))}
      </ul>
    </section>
  );
}

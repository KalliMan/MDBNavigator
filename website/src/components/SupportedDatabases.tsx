import { LuDatabase } from 'react-icons/lu';
import { SiMariadb, SiMongodb, SiMysql, SiPostgresql, SiSqlite } from 'react-icons/si';
import { container } from './startPageStyles';

// Each logo in its own colour on the light theme; in the dark theme all in the text's colour, because some can't be
// seen on dark grey. The set of icons has no MS SQL Server logo, so that one gets a plain database.
const DATABASES = [
  { name: 'PostgreSQL', Icon: SiPostgresql, size: 30, color: 'text-[#336791]' },
  { name: 'MS SQL Server', Icon: LuDatabase, size: 30, color: 'text-[#b91c1c]' },
  { name: 'MySQL', Icon: SiMysql, size: 38, color: 'text-[#00618a]' },
  { name: 'MariaDB', Icon: SiMariadb, size: 34, color: 'text-[#003545]' },
  { name: 'SQLite', Icon: SiSqlite, size: 28, color: 'text-[#0f5c8c]' },
  { name: 'MongoDB', Icon: SiMongodb, size: 30, color: 'text-[#00684a]' },
];

// What the app connects to, on the first screen.
export default function SupportedDatabases() {
  return (
    <section aria-label="Supported databases" className={`${container} pb-7`}>
      <ul className="grid grid-cols-[repeat(auto-fit,minmax(150px,1fr))] gap-x-4 gap-y-3.5 text-lg font-semibold">
        {DATABASES.map(({ name, Icon, size, color }) => (
          <li key={name} className="flex items-center gap-[11px]">
            <Icon aria-hidden="true" size={size} className={`flex-none ${color} dark:text-fg`} />
            {name}
          </li>
        ))}
      </ul>
    </section>
  );
}

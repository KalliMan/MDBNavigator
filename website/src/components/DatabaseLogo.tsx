import { SiMariadb, SiMongodb, SiMysql, SiPostgresql, SiSqlite } from 'react-icons/si';

// Each logo in its own colour on the light theme; in the dark theme all in the text's colour, because some can't be
// seen on dark grey.
const LOGOS = {
  PostgreSQL: { Icon: SiPostgresql, size: 26, color: 'text-[#336791]' },
  MySQL: { Icon: SiMysql, size: 32, color: 'text-[#00618a]' },
  MariaDB: { Icon: SiMariadb, size: 30, color: 'text-[#003545]' },
  SQLite: { Icon: SiSqlite, size: 24, color: 'text-[#0f5c8c]' },
  MongoDB: { Icon: SiMongodb, size: 26, color: 'text-[#00684a]' },
};

// The set of icons has no logo of MS SQL Server, and its newer versions have none of Oracle, so those two come from
// elsewhere (the owner, 2027-01-02): SQL Server's sail is a file in public/logos/, which has its licence in it, and
// Oracle's red "O" is drawn here. Both are their makers' marks and keep their colours in the dark theme.

interface DatabaseLogoProps {
  name: keyof typeof LOGOS | 'MS SQL Server' | 'Oracle';
  small?: boolean;   // for MS SQL Server and Oracle only: as high as the lines of the front page's list
}

// The logo beside a database's name. It says nothing that the name doesn't, so screen readers skip it.
export default function DatabaseLogo({ name, small = false }: DatabaseLogoProps) {
  const size = small ? 26 : 32;
  let picture;
  if (name === 'MS SQL Server') {
    picture = <img src="/logos/sql-server.svg" alt="" width={size} height={size} />;
  } else if (name === 'Oracle') {
    picture = (
      <svg width={size} height={size} viewBox="0 0 32 32">
        <rect x="3" y="8" width="26" height="16" rx="8" fill="none" stroke="#c74634" strokeWidth="5" />
      </svg>
    );
  } else {
    const { Icon, size: iconSize, color } = LOGOS[name];
    picture = <Icon size={iconSize} className={`${color} dark:text-fg`} />;
  }

  // The logos differ in width: in boxes of one width the names stand in a line.
  return <span aria-hidden="true" className="flex w-8 flex-none justify-center">{picture}</span>;
}

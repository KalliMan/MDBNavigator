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

// The set of icons has no logo of MS SQL Server, and its newer versions have none of Oracle, so those two get a tile
// with letters, drawn here: never their makers' own logos. White on these colours is readable in both themes, so they
// stay as they are in the dark one.
const TILES = {
  'MS SQL Server': { letters: 'MS', fill: '#b91c1c', fontSize: 14, y: 21 },
  Oracle: { letters: 'ORA', fill: '#b45309', fontSize: 12, y: 20.3 },
};

interface DatabaseLogoProps {
  name: keyof typeof LOGOS | keyof typeof TILES;
  small?: boolean;   // for the tiles only: as high as the lines of the front page's list
}

// The logo beside a database's name. It says nothing that the name doesn't, so screen readers skip it.
export default function DatabaseLogo({ name, small = false }: DatabaseLogoProps) {
  let picture;
  if (name === 'MS SQL Server' || name === 'Oracle') {
    const { letters, fill, fontSize, y } = TILES[name];
    const size = small ? 26 : 32;
    picture = (
      <svg width={size} height={size} viewBox="0 0 32 32">
        <rect x="1" y="3" width="30" height="26" rx="5" fill={fill} />
        <text x="16" y={y} textAnchor="middle" fontWeight="700" fontSize={fontSize} fill="#ffffff">{letters}</text>
      </svg>
    );
  } else {
    const { Icon, size, color } = LOGOS[name];
    picture = <Icon size={size} className={`${color} dark:text-fg`} />;
  }

  // The logos differ in width: in boxes of one width the names stand in a line.
  return <span aria-hidden="true" className="flex w-8 flex-none justify-center">{picture}</span>;
}

import type { DemoSettings } from "../../models/auth/auth";
import { ServerType } from "../../types/serverTypeOptions";

// The servers' names on the demo's start pages. "MySQL / MariaDB" is the connect dialog's name for the entry, and stays
// right whichever of the two the demo runs.
const NAMES: Record<ServerType, string> = {
  [ServerType.None]: '',
  [ServerType.PostgreSQL]: 'PostgreSQL',
  [ServerType.MSSQLServer]: 'SQL Server',
  [ServerType.MySQL]: 'MySQL / MariaDB',
  // Never a sample: guests don't get SQLite (docs/specs/sqlite.md, 2.13l).
  [ServerType.SQLite]: 'SQLite',
  // Not a sample yet (docs/specs/mongodb.md, 2.15h).
  [ServerType.MongoDB]: 'MongoDB',
};

// ['PostgreSQL', 'SQL Server', 'MySQL / MariaDB']: the servers a guest is connected to.
export function demoServerNames(demo: DemoSettings | null | undefined): string[] {
  return [ServerType.PostgreSQL, ...(demo?.otherSamples ?? []).map(sample => sample.serverType)].map(type => NAMES[type]);
}

// 'PostgreSQL', 'PostgreSQL and SQL Server', 'PostgreSQL, SQL Server and MySQL / MariaDB'
export function joinNames(names: string[]): string {
  return names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}` : names.join('');
}

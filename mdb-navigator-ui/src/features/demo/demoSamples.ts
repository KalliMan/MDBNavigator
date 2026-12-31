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
  // What the demo runs, not MongoDB's own server (docs/specs/mongodb.md, 2.15h). FERRETDB_NOTE says what it is.
  [ServerType.MongoDB]: 'FerretDB',
  // Never a sample: guests don't get Oracle (docs/specs/oracle.md, decision 2).
  [ServerType.Oracle]: 'Oracle',
};

const NUMBERS = ['no', 'one', 'two', 'three', 'four'];

// ['PostgreSQL', 'SQL Server', 'MySQL / MariaDB']: the servers a guest is connected to.
export function demoServerNames(demo: DemoSettings | null | undefined): string[] {
  return [ServerType.PostgreSQL, ...(demo?.otherSamples ?? []).map(sample => sample.serverType)].map(type => NAMES[type]);
}

const FERRETDB_NOTE = "FerretDB is an open-source database that understands MongoDB's commands.";

// Many know MongoDB and not FerretDB. Null without that sample.
export function ferretDbNote(demo: DemoSettings | null | undefined): string | null {
  return demo?.otherSamples.some(sample => sample.serverType === ServerType.MongoDB) ? FERRETDB_NOTE : null;
}

// 'a sample database', or 'two sample databases (PostgreSQL and SQL Server)': what a guest is connected to.
export function describeSamples(names: string[]): string {
  return names.length > 1
    ? `${NUMBERS[names.length] ?? names.length} sample databases (${joinNames(names)})`
    : 'a sample database';
}

// 'PostgreSQL', 'PostgreSQL and SQL Server', 'PostgreSQL, SQL Server and MySQL / MariaDB'
export function joinNames(names: string[]): string {
  return names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}` : names.join('');
}

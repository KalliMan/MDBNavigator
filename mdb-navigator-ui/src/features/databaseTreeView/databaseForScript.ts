// The database that a script about a whole database is opened on (and asked from): never the one the script is about, since
// PostgreSQL and SQL Server refuse to drop or rename the database a session is in, and on MySQL the tab would be left without
// its database. In this order: the connection's own, the one every server of the type has, any other of the list. When there
// is no other, the target itself (or '' for a new one), and the server then says why it can't be done.
export function databaseForScript(
  target: string | null,
  databases: string[],
  defaultDatabase: string | null | undefined,
  serverDatabase: string | undefined
): string {
  const found = [defaultDatabase, serverDatabase, ...databases]
    .find((name): name is string => !!name && name !== target && databases.includes(name));
  return found ?? target ?? '';
}

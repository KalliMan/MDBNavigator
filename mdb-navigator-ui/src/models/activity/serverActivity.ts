// What GET /api/serverActivity/... returns (camelCase JSON of the Workbench DTOs).

export interface ServerSession {
  pid: number;
  // SQL Server gives a closed session's pid to a new one, MySQL and MariaDB start again after a restart (and behind one address
  // there can be several servers), and Oracle does both: this tells them apart, and goes back with a request to cancel or end the session, so never
  // another one is stopped. PostgreSQL has none.
  sessionKey?: string | null;
  database: string | null;
  userName: string | null;
  applicationName: string | null;
  clientAddress: string | null;
  // active, idle, idle in transaction, ... as PostgreSQL names it; SQL Server, MySQL, MariaDB and Oracle also have "rolling back",
  // Oracle also "killed" (ended, and not gone yet).
  state: string | null;
  // "Lock: transactionid" style (SQL Server: the wait type, LCK_M_X; MySQL and MariaDB: "InnoDB lock wait" or the server's
  // own words, "Waiting for table metadata lock"); null when the session is not waiting.
  waitEvent: string | null;
  // Seconds since the current query started (while active), or since the last one did.
  querySeconds: number | null;
  // Seconds the open transaction has lasted; null without one.
  transactionSeconds: number | null;
  // Cut to 2,000 characters. "<insufficient privilege>" when the database user may not see it.
  query: string | null;
  // The sessions this one waits for.
  blockedBy: number[];
}

export interface ServerLock {
  pid: number;
  userName: string | null;
  database: string | null;
  // relation, transactionid, tuple, advisory, ...; SQL Server: OBJECT, KEY, ..., "KEY (4999)" for that many; MySQL: RECORD,
  // TABLE, "METADATA TABLE", ...
  lockType: string;
  mode: string;
  granted: boolean;
  // schema.table for a lock on a relation of the connected database; null otherwise.
  relation: string | null;
  // Cut to 500 characters.
  query: string | null;
}

export interface TableSize {
  schema: string;
  name: string;
  // The planner's estimate; null when the table was never analysed.
  estimatedRows: number | null;
  tableBytes: number;
  indexBytes: number;
  totalBytes: number;
}

export interface SessionsResult {
  connectionId: string;
  dataSource: string;
  sessions: ServerSession[];
  // The permission the database user needs to see other users' sessions; null when it sees them. PostgreSQL shows them all
  // (with "<insufficient privilege>" for their queries); MySQL and MariaDB still list the user's own; Oracle and SQL Server list none.
  missingPermission: string | null;
  // The instance these sessions are of, when the server is a cluster of several and shows one (Oracle); null otherwise.
  instance: string | null;
}

export interface LocksResult {
  connectionId: string;
  dataSource: string;
  locks: ServerLock[];
  // The server lists a lock only while some session waits for it (MariaDB): an empty list doesn't mean nothing is locked.
  onlyWaitedFor: boolean;
  // As SessionsResult.instance.
  instance: string | null;
}

export interface TableSizesResult {
  connectionId: string;
  dataSource: string;
  databaseName: string;
  tables: TableSize[];
  // Tables left out because another session holds an exclusive lock on them (measuring one would wait for it).
  lockedTables: number;
  // Oracle, for another user's tables: the sizes are from the last statistics, and so many tables have none and are left out.
  isEstimate: boolean;
  unknownTables: number;
}

// done is false (still a success) when the session had already ended, or its key no longer matches.
export interface ActivityActionResult {
  done: boolean;
}

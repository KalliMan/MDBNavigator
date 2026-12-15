// What GET /api/serverActivity/... returns (camelCase JSON of the Workbench DTOs).

export interface ServerSession {
  pid: number;
  // SQL Server gives a closed session's pid to a new one: this tells them apart, and goes back with a request to end the
  // session, so never another one is ended. PostgreSQL has none.
  sessionKey?: string | null;
  database: string | null;
  userName: string | null;
  applicationName: string | null;
  clientAddress: string | null;
  // active, idle, idle in transaction, ... as PostgreSQL names it; SQL Server also has "rolling back".
  state: string | null;
  // "Lock: transactionid" style (SQL Server: the wait type, LCK_M_X); null when the session is not waiting.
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
  // relation, transactionid, tuple, advisory, ...; SQL Server: OBJECT, KEY, ..., "KEY (4999)" for that many.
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
  // The permission the database user needs to see other sessions; null when it sees them. Only SQL Server hides them.
  missingPermission: string | null;
}

export interface LocksResult {
  connectionId: string;
  dataSource: string;
  locks: ServerLock[];
}

export interface TableSizesResult {
  connectionId: string;
  dataSource: string;
  databaseName: string;
  tables: TableSize[];
  // Tables left out because another session holds an exclusive lock on them (measuring one would wait for it).
  lockedTables: number;
}

// done is false (still a success) when the session had already ended.
export interface ActivityActionResult {
  done: boolean;
}

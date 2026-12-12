// What GET /api/serverActivity/... returns (camelCase JSON of the Workbench DTOs).

export interface ServerSession {
  pid: number;
  database: string | null;
  userName: string | null;
  applicationName: string | null;
  clientAddress: string | null;
  // active, idle, idle in transaction, ... as the server names it.
  state: string | null;
  // "Lock: transactionid" style; null when the session is not waiting.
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
  // relation, transactionid, tuple, advisory, ...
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

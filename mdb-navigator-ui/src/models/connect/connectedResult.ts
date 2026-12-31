import { ConnectionBase } from "./connectionBase";
import { DatabaseFeature } from "./databaseFeature";

// For SQLite the API sends encryption null, an empty serverName and userName, and the port 0: nothing reads them there.
export interface ConnectedResult extends ConnectionBase {
  connectionId: string;
  connectionName: string;
  // Set when it was opened with that saved connection's remembered password, so a reconnect can use it again.
  savedConnectionId?: string | null;
  // What the server type can do beyond connecting and browsing; the UI offers only these.
  features: DatabaseFeature[];
  // Oracle: the schema that was opened, because databaseName is the service there. Null or missing: databaseName is it.
  openDatabaseName?: string | null;
}

// The database that the connection opens first: the one the tree marks and a new query goes to.
export function openDatabaseOf(connected: ConnectedResult | null | undefined): string | null {
  return connected?.openDatabaseName ?? connected?.databaseName ?? null;
}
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
}
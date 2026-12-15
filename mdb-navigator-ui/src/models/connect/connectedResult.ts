import { ConnectionBase } from "./connectionBase";
import { DatabaseFeature } from "./databaseFeature";

export interface ConnectedResult extends ConnectionBase {
  connectionId: string;
  connectionName: string;
  // Set when it was opened with that saved connection's remembered password, so a reconnect can use it again.
  savedConnectionId?: string | null;
  // What the server type can do beyond connecting and browsing; the UI offers only these.
  features: DatabaseFeature[];
}
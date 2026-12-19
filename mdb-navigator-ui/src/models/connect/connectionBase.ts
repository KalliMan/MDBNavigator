import { ServerType } from "../../types/serverTypeOptions";
import { ConnectionEncryption } from "./encryption";

// With how it is encrypted: what is sent to connect, what the connect result says and what a saved entry keeps.
export interface ConnectionBase extends ConnectionEncryption {
  serverType: ServerType;
  serverName: string;
  port?: number;
  userName: string;
  // The database opened when a request names none; null: the server's default.
  databaseName?: string | null;
}

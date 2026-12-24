import { ConnectionBase } from "./connectionBase";
import { ConnectionEncryption } from "./encryption";

// The three encryption fields are left out for SQLite, which has no network: the API refuses any value there.
export interface ConnectionSettings extends Omit<ConnectionBase, keyof ConnectionEncryption>, Partial<ConnectionEncryption> {
  password: string;
  // With an empty password: the server uses this saved connection's remembered password.
  savedConnectionId?: string | null;
}

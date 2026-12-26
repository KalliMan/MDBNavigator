import { ConnectionBase } from "../models/connect/connectionBase";
import { ConnectionEncryption } from "../models/connect/encryption";
import { sqlDialect, usesNetwork } from "../models/connect/sqlDialect";
import { serverTypeText } from "../types/serverTypeOptions";

// What a connection's color and address come from.
type ServerAddress = Omit<ConnectionBase, keyof ConnectionEncryption>;

// Each connection gets a color for its tree node, query tabs and query bar, so it is clear where a query runs.
// The palette for the hashed color and the color picker (1.2b); a saved connection may also have one of these.
export const CONNECTION_COLORS = ['#16a34a', '#ea580c', '#7c3aed', '#0284c7', '#db2777', '#ca8a04'];

export const UNKNOWN_CONNECTION_COLOR = '#8b929c';

// Picked once, when the connection is made (the connect reducer keeps it). The preferred color comes from the
// server's address, so a server keeps its color across reconnects and reloads. When an open connection already
// has that color (the same server twice, or a hash clash), the next free one is used so they can be told apart.
// Only with more open connections than colors do two share one.
export function pickConnectionColor(connection: ServerAddress, usedColors: string[]): string {
  const key = `${connection.serverName}:${connection.port ?? ''}:${connection.userName}`.toLowerCase();
  let hash = 0;
  for (let i = 0; i < key.length; i++) {
    hash = (hash * 31 + key.charCodeAt(i)) >>> 0;
  }
  const preferred = hash % CONNECTION_COLORS.length;
  for (let i = 0; i < CONNECTION_COLORS.length; i++) {
    const color = CONNECTION_COLORS[(preferred + i) % CONNECTION_COLORS.length];
    if (!usedColors.includes(color)) {
      return color;
    }
  }
  return CONNECTION_COLORS[preferred];
}

// The color a connection gets without a chosen one and with no other connection open: shown in the saved list and for "Automatic".
export function autoConnectionColor(connection: ServerAddress): string {
  return pickConnectionColor(connection, []);
}

// user@host:port, as shown in the query bar; host:port without a sign-in (MongoDB); "SQLite" for the server's folder of files, which has neither.
export function connectionAddress(connection: ServerAddress): string {
  if (!usesNetwork(sqlDialect(connection.serverType))) {
    return serverTypeText(connection.serverType);
  }
  return `${connection.userName ? `${connection.userName}@` : ''}${connection.serverName}${connection.port ? `:${connection.port}` : ''}`;
}

import { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer';
import { DatabaseFeature } from '../../models/connect/databaseFeature';
import { SqlDialect, sqlDialect } from '../../models/connect/sqlDialect';
import { ServerType } from '../../types/serverTypeOptions';
import { findConnection } from '../databaseCommand/queryBar/queryTargets';

// What a connection's server type can do, by connection id (the tree, workspace views and query tabs carry only the id).
// null when the connection is unknown (disconnected: no connect result), so a disconnected tab keeps its buttons,
// disabled with the "Disconnected" tooltip, as before; see offersFeature. A connect result from an API older than the
// UI (no features) offers nothing.
export function featuresOf(connections: DatabaseServerConnection[], connectionId: string): ReadonlySet<DatabaseFeature> | null {
  const result = findConnection(connections, connectionId)?.connectedResult;
  return result ? new Set(result.features ?? []) : null;
}

// Whether to offer an action of this feature: yes when the server type has it, and also when the connection is unknown
// (features null): then the action stays visible and its own "Disconnected" check disables it. Only a known server
// type without the feature hides it.
export function offersFeature(features: ReadonlySet<DatabaseFeature> | null, feature: DatabaseFeature): boolean {
  return features === null || features.has(feature);
}

// The connection's server type; null when the connection is unknown (disconnected).
export function serverTypeOf(connections: DatabaseServerConnection[], connectionId: string): ServerType | null {
  return findConnection(connections, connectionId)?.connectedResult?.serverType ?? null;
}

export function dialectOf(connections: DatabaseServerConnection[], connectionId: string): SqlDialect {
  return sqlDialect(serverTypeOf(connections, connectionId));
}

// The tooltip of an action the server type can't do; the API's own words for the same refusal.
export function notAvailableText(serverType: ServerType | null): string {
  return serverType ? `Not available for ${serverType}.` : 'Not available for this server.';
}

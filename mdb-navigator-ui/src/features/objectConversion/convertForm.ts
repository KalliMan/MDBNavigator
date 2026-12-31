import type { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer';
import { convertsObjects, hasRoutines, sqlDialect } from '../../models/connect/sqlDialect';
import type { ConversionCheckResult, ConversionRequest, ConvertSource, ObjectKind } from '../../models/objectConversion/objectConversion';
import { ServerType } from '../../types/serverTypeOptions';
import { featuresOf, serverTypeOf } from '../connect/connectionFeatures';

// What the Convert to… dialog's form holds. Pure helpers, so the rules have unit tests.
export interface ConvertForm {
  connectionId: string;
  databaseName: string;
  schema: string;
  name: string;
  // The requestKey under which "Replace the existing one" was chosen. The choice is about that object only, so another name
  // or target has none.
  replaceKey: string | null;
}

// The answer of check, or why there is none, with the request that it belongs to.
export interface CheckState {
  key: string;
  result: ConversionCheckResult | null;
  error: string | null;
}

export const KIND_WORDS: Record<ObjectKind, string> = { Procedure: 'procedure', Function: 'function', View: 'view' };

// The servers an object of this kind can be converted for: connected, able to take a script and to run it, and of another
// type. MySQL and MariaDB are one type here, so another connection of it counts: the server says when both are the same
// product. A procedure or function also needs a type that has them, and Oracle isn't one of them yet (convertsObjects).
export function convertTargetsFor(
  connections: DatabaseServerConnection[], sourceConnectionId: string, kind: ObjectKind,
): DatabaseServerConnection[] {
  const sourceType = serverTypeOf(connections, sourceConnectionId);
  if (!sourceType) {
    return [];
  }
  return connections.filter(c => {
    const result = c.connectedResult;
    if (!result) {
      return false;
    }
    const features = featuresOf(connections, result.connectionId);
    const isOther = result.serverType !== sourceType
      || (sourceType === ServerType.MySQL && result.connectionId !== sourceConnectionId);
    return isOther && features?.has('Scripts') === true && features.has('RunQueries') && convertsObjects(sqlDialect(result.serverType))
      && (kind === 'View' || hasRoutines(sqlDialect(result.serverType)));
  });
}

// Edge spaces of a typed name are dropped, as for a copy's new table: they are nearly always a slip.
export function conversionRequest(source: ConvertSource, form: ConvertForm): ConversionRequest {
  return {
    sourceConnectionId: source.connectionId,
    sourceDatabase: source.databaseName,
    sourceSchema: source.schema,
    sourceName: source.name,
    kind: source.kind,
    targetConnectionId: form.connectionId,
    targetDatabase: form.databaseName,
    targetSchema: form.schema,
    targetName: form.name.trim(),
  };
}

// One text for one request: an answer of check counts only for the form that it was asked for.
export function requestKey(request: ConversionRequest): string {
  return JSON.stringify(request);
}

// null: check can be asked. Otherwise what is missing.
export function incompleteReason(request: ConversionRequest): string | null {
  if (!request.targetConnectionId || !request.targetDatabase) {
    return 'Pick a database.';
  }
  if (!request.targetSchema) {
    return 'Pick a schema.';
  }
  if (!request.targetName) {
    return 'Enter a name.';
  }
  return null;
}

// Whether the user chose to replace what has the name. Only while something has it that can be replaced.
export function isReplacing(replaceKey: string | null, key: string, result: ConversionCheckResult | null): boolean {
  return replaceKey === key && !!result && result.existingKind !== null && result.whyNotReplace === null;
}

export interface ConvertReadiness {
  // Whether Convert can be pressed.
  ready: boolean;
  // The sentence under the form when it can't; null when something else on screen says why, or the answer is on its way.
  reason: string | null;
  // The answer for the form as it is; null while it is on its way.
  result: ConversionCheckResult | null;
  replace: boolean;
}

export function readiness(request: ConversionRequest, check: CheckState | null, replaceKey: string | null): ConvertReadiness {
  const incomplete = incompleteReason(request);
  const key = requestKey(request);
  const result = incomplete === null && check?.key === key ? check.result : null;
  const replace = isReplacing(replaceKey, key, result);
  if (incomplete !== null) {
    return { ready: false, reason: incomplete, result, replace };
  }
  if (!result || result.problem !== null) {
    return { ready: false, reason: null, result, replace };
  }
  if (result.existingKind !== null && !replace) {
    return { ready: false, reason: 'The name is taken. Use another name, or replace the existing one.', result, replace };
  }
  return { ready: true, reason: null, result, replace };
}

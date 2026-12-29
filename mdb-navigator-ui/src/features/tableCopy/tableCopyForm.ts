import type { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer';
import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import type { TableCopyMode, TableCopyRequest, TableRef } from '../../models/tableCopy/tableCopy';
import { TABLE_NAME_MAX_LENGTH } from '../../models/tableCopy/tableCopyLimits';
import { serverTypeText, type ServerType } from '../../types/serverTypeOptions';
import { connectionAddress } from '../../utils/connectionColor';
import { featuresOf, serverTypeOf } from '../connect/connectionFeatures';
import { objectText } from '../databaseTreeView/objectText';

// Which of the menu's two entries opened the dialog: Copy Table… stays on the source's own connection, Copy Table to Another
// Server… offers only the others.
export type CopyDestination = 'SameServer' | 'OtherServer';

// What the Copy Table dialog's form holds. Pure helpers, so the rules have unit tests.
export interface CopyForm {
  connectionId: string;
  databaseName: string;
  schema: string;
  mode: TableCopyMode;
  // The name typed for a new table (mode Create) and the table picked (mode Append): each keeps its value when the
  // mode is switched back and forth.
  newTable: string;
  existingTable: string;
}

// The connections a table can be copied into: connected, and of the source's server type and able to copy tables (CopyTable), or
// of another type when the source's tables can be read for such a copy (CopyToOtherTypes) and this server can take them
// (CopyFromOtherTypes). MySQL and MariaDB are one type. The source's own connection counts (another database, or another table
// in the same one). A demo guest gets only the other types: they may review a copy, which one within a type doesn't have.
export function copyTargetConnections(
  connections: DatabaseServerConnection[], sourceConnectionId: string, isGuest = false,
): DatabaseServerConnection[] {
  const sourceType = serverTypeOf(connections, sourceConnectionId);
  if (!sourceType) {
    return [];
  }
  const isReadable = featuresOf(connections, sourceConnectionId)?.has('CopyToOtherTypes') === true;
  // A target is always a known connection, so featuresOf's "unknown" (null) is no target: no features, no target.
  return connections.filter(c => {
    if (!c.connectedResult) {
      return false;
    }
    const features = featuresOf(connections, c.connectedResult.connectionId);
    return c.connectedResult.serverType === sourceType
      ? !isGuest && features?.has('CopyTable') === true
      : isReadable && features?.has('CopyFromOtherTypes') === true;
  });
}

// The connections one of the two entries offers. A second connection to the same server is another server here, as in the tree.
export function copyTargetsFor(
  destination: CopyDestination, connections: DatabaseServerConnection[], sourceConnectionId: string, isGuest = false,
): DatabaseServerConnection[] {
  return copyTargetConnections(connections, sourceConnectionId, isGuest)
    .filter(c => (c.connectedResult?.connectionId === sourceConnectionId) === (destination === 'SameServer'));
}

// Whether the copy goes to another database type: then the dialog shows a review first.
export function isAcrossTypes(connections: DatabaseServerConnection[], sourceConnectionId: string, targetConnectionId: string): boolean {
  const source = serverTypeOf(connections, sourceConnectionId);
  const target = serverTypeOf(connections, targetConnectionId);
  return source !== null && target !== null && source !== target;
}

// The choices of the Server field. The type is named only when there is more than one, the source's (sourceType) included: names
// and addresses rarely tell it.
export function serverChoices(targets: DatabaseServerConnection[], sourceType: ServerType | null = null): { value: string; text: string }[] {
  const connected = targets.flatMap(c => (c.connectedResult ? [{ name: c.name, result: c.connectedResult }] : []));
  const types = new Set(connected.map(c => c.result.serverType));
  if (sourceType !== null) {
    types.add(sourceType);
  }
  const hasTypes = types.size > 1;
  return connected.map(({ name, result }) => ({
    value: result.connectionId,
    text: `${name}${hasTypes ? ` · ${serverTypeText(result.serverType)}` : ''} (${connectionAddress(result)})`,
  }));
}

// Schemas a table can be copied into: not the system ones.
export function targetSchemas(schemas: string[]): string[] {
  return schemas.filter(s =>
    s !== 'pg_catalog' && s !== 'information_schema' && !s.startsWith('pg_toast') && !s.startsWith('pg_temp_'));
}

// The schema picked first: the source's when the target has it, else the first of the search path it has, else the first.
export function defaultSchema(schemas: string[], searchPath: string[], sourceSchema: string): string {
  if (schemas.includes(sourceSchema)) {
    return sourceSchema;
  }
  return searchPath.find(s => schemas.includes(s)) ?? schemas[0] ?? '';
}

// The tables (not views) of one schema, sorted by name.
export function tablesIn(relations: CompletionRelation[], schema: string): string[] {
  return relations
    .filter(r => r.kind === 'table' && r.schema === schema)
    .map(r => r.name)
    .sort((a, b) => a.localeCompare(b));
}

// The name offered for the copy, cut to the server type's limit.
export function defaultCopyName(table: string, maxLength = TABLE_NAME_MAX_LENGTH): string {
  return `${table}_copy`.slice(0, maxLength);
}

// The new table's name after another server was picked. Only a name that is still the offered one is offered again, for the
// other server type's limit.
export function nameForServer(name: string, table: string, oldMaxLength: number, newMaxLength: number): string {
  return name === defaultCopyName(table, oldMaxLength) ? defaultCopyName(table, newMaxLength) : name;
}

// The table name the form will copy into, for the mode picked. Edge spaces of a typed name are dropped: they are nearly
// always a slip. A picked table's name stays as it is: " film" is another table than "film".
export function targetTableName(form: CopyForm): string {
  return form.mode === 'Create' ? form.newTable.trim() : form.existingTable;
}

// The table on the dialog's "To" line, while the form is filled in: a schema that is still loading is left out, and a name that
// isn't there yet is "…".
export function targetTableText(form: CopyForm, showSchema: boolean): string {
  return objectText(form.schema, targetTableName(form) || '…', showSchema && form.schema !== '');
}

// Which table goes where, for the review and for the copy itself.
export function copyRequest(source: TableRef, form: CopyForm): TableCopyRequest {
  return {
    sourceConnectionId: source.connectionId,
    sourceDatabase: source.databaseName,
    sourceSchema: source.schema,
    sourceTable: source.table,
    targetConnectionId: form.connectionId,
    targetDatabase: form.databaseName,
    targetSchema: form.schema,
    targetTable: targetTableName(form),
    mode: form.mode,
  };
}

// Why Copy (or Review, to another database type) is disabled, or null when it can start. existingTables: the tables of the picked schema, null while unknown
// (the server checks again when the copy starts).
export function cannotStartReason(form: CopyForm, source: TableRef, existingTables: string[] | null, maxLength = TABLE_NAME_MAX_LENGTH): string | null {
  if (!form.connectionId || !form.databaseName) {
    return 'Pick a database.';
  }
  if (!form.schema) {
    return 'Pick a schema.';
  }
  const table = targetTableName(form);
  if (form.mode === 'Create') {
    if (table === '') {
      return 'Enter a table name.';
    }
    if (table.length > maxLength) {
      return `The table name can be at most ${maxLength} characters.`;
    }
  } else if (table === '') {
    return 'Pick a table.';
  }
  if (form.connectionId === source.connectionId && form.databaseName === source.databaseName
      && form.schema === source.schema && table === source.table) {
    return "A table can't be copied into itself.";
  }
  if (form.mode === 'Create' && existingTables?.includes(table)) {
    return 'That table already exists here. Choose another name, or add the rows to it.';
  }
  return null;
}

import type { DatabaseServerConnection } from '../../contexts/databaseServerConnect/DatabaseServerConnectReducer';
import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import type { TableCopyMode, TableRef } from '../../models/tableCopy/tableCopy';
import { TABLE_NAME_MAX_LENGTH } from '../../models/tableCopy/tableCopyLimits';
import { featuresOf, serverTypeOf } from '../connect/connectionFeatures';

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

// The connections a table can be copied into: connected, able to copy tables (CopyTable), and of the source's server
// type. Copying across server types is a roadmap item of its own; the API refuses it. The source's own connection
// counts (another database, or another table in the same one).
export function copyTargetConnections(connections: DatabaseServerConnection[], sourceConnectionId: string): DatabaseServerConnection[] {
  const sourceType = serverTypeOf(connections, sourceConnectionId);
  if (!sourceType) {
    return [];
  }
  // A target is always a known connection, so featuresOf's "unknown" (null) is no target: no features, no target.
  return connections.filter(c => c.connectedResult
    && c.connectedResult.serverType === sourceType
    && featuresOf(connections, c.connectedResult.connectionId)?.has('CopyTable') === true);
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

// The table name the form will copy into, for the mode picked. Edge spaces of a typed name are dropped: they are nearly
// always a slip. A picked table's name stays as it is: " film" is another table than "film".
export function targetTableName(form: CopyForm): string {
  return form.mode === 'Create' ? form.newTable.trim() : form.existingTable;
}

// Why Copy is disabled, or null when it can start. existingTables: the tables of the picked schema, null while unknown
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

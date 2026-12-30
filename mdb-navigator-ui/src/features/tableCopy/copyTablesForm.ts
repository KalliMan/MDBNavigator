import type { CompletionRelation } from '../../models/schema/completion/completionSchema';
import type { Table } from '../../models/schema/table/table';
import type { BatchCopyMode, CopyTablesSource, TableCopyBatchRequest } from '../../models/tableCopy/tableCopyBatch';
import { MAX_TABLES_PER_BATCH } from '../../models/tableCopy/tableCopyLimits';

// What the Copy Tables dialog's form holds. Pure helpers, so the rules have unit tests.
export interface CopyTablesForm {
  sourceSchema: string;
  connectionId: string;
  databaseName: string;
  schema: string;
  // Names of the source schema's tables. May hold some that can't be copied now; use effectiveSelection. They stay when
  // the mode changes.
  selected: ReadonlySet<string>;
  mode: BatchCopyMode;
}

// The tables to offer. Without partitions: their partitioned table brings their rows, so Select all would copy them twice.
export function offeredTables(tables: Table[]): Table[] {
  return tables.filter(t => !t.isPartition);
}

// The schemas that have tables, sorted.
export function sourceSchemas(tables: Table[]): string[] {
  return [...new Set(tables.map(t => t.databaseSchema))].sort((a, b) => a.localeCompare(b));
}

// The tables of one schema, sorted by name.
export function tablesOf(tables: Table[], schema: string): string[] {
  return tables.filter(t => t.databaseSchema === schema).map(t => t.name).sort((a, b) => a.localeCompare(b));
}

// The source schema picked first: the first of the search path that has tables, else the first.
export function firstSourceSchema(schemas: string[], searchPath: string[]): string {
  return searchPath.find(s => schemas.includes(s)) ?? schemas[0] ?? '';
}

const keyOf = (name: string, ignoreCase: boolean) => (ignoreCase ? name.toLowerCase() : name);

// The names among `tables` that the target schema already has. Views count: they share the names. ignoreCase: the target
// says that Film and film are one name (caseSensitive === false).
export function takenNames(tables: string[], relations: CompletionRelation[], schema: string, ignoreCase: boolean): ReadonlySet<string> {
  const there = new Set(relations.filter(r => r.schema === schema).map(r => keyOf(r.name, ignoreCase)));
  return new Set(tables.filter(t => there.has(keyOf(t, ignoreCase))));
}

// The names among `tables` that the target schema has no table of: what can't be copied into. A view doesn't count.
export function missingNames(tables: string[], relations: CompletionRelation[], schema: string, ignoreCase: boolean): ReadonlySet<string> {
  const there = new Set(relations.filter(r => r.schema === schema && r.kind === 'table').map(r => keyOf(r.name, ignoreCase)));
  return new Set(tables.filter(t => !there.has(keyOf(t, ignoreCase))));
}

// The names that can't be ticked: taken ones for new tables, missing ones for tables that are there.
export function blockedNames(
  mode: BatchCopyMode, tables: string[], relations: CompletionRelation[], schema: string, ignoreCase: boolean,
): ReadonlySet<string> {
  return mode === 'Create' ? takenNames(tables, relations, schema, ignoreCase) : missingNames(tables, relations, schema, ignoreCase);
}

// What will be copied, in the list's order: ticked, still there, and not blocked.
export function effectiveSelection(tables: string[], selected: ReadonlySet<string>, blocked: ReadonlySet<string>): string[] {
  return tables.filter(t => selected.has(t) && !blocked.has(t));
}

// Two ticked tables that would be one name on the target, or null.
export function clashingNames(tables: string[], ignoreCase: boolean): [string, string] | null {
  const seen = new Map<string, string>();
  for (const table of tables) {
    const key = keyOf(table, ignoreCase);
    const other = seen.get(key);
    if (other !== undefined) {
      return [other, table];
    }
    seen.set(key, table);
  }
  return null;
}

// The tables whose name contains the filter, ignoring case; all for an empty one.
export function filterTables(tables: string[], filter: string): string[] {
  const text = filter.trim().toLowerCase();
  return text === '' ? tables : tables.filter(t => t.toLowerCase().includes(text));
}

// Why Copy (or Review, to another database type) is disabled, or null when it can start. tables: the effective selection.
// showSchema: the target has schemas.
export function cannotStartReason(
  form: CopyTablesForm, source: CopyTablesSource, tables: string[], ignoreCase: boolean, showSchema: boolean,
): string | null {
  if (!form.connectionId || !form.databaseName) {
    return 'Pick a database.';
  }
  if (!form.schema) {
    return 'Pick a schema.';
  }
  if (form.connectionId === source.connectionId && form.databaseName === source.databaseName && form.schema === form.sourceSchema) {
    return form.mode === 'Create'
      ? `The tables keep their names, so they need another database${showSchema ? ' or schema' : ''}.`
      : `The tables can't be copied into themselves. Pick another database${showSchema ? ' or schema' : ''}.`;
  }
  if (tables.length === 0) {
    return 'Pick at least one table.';
  }
  if (tables.length > MAX_TABLES_PER_BATCH) {
    return `At most ${MAX_TABLES_PER_BATCH} tables can be copied at once.`;
  }
  const clash = clashingNames(tables, ignoreCase);
  if (clash) {
    return `${clash[0]} and ${clash[1]} would be one table there. Leave one of them out.`;
  }
  return null;
}

// Which tables go where, for the review and for the copy itself.
export function batchRequest(source: CopyTablesSource, form: CopyTablesForm, tables: string[]): TableCopyBatchRequest {
  return {
    sourceConnectionId: source.connectionId,
    sourceDatabase: source.databaseName,
    sourceSchema: form.sourceSchema,
    targetConnectionId: form.connectionId,
    targetDatabase: form.databaseName,
    targetSchema: form.schema,
    tables,
    mode: form.mode,
  };
}

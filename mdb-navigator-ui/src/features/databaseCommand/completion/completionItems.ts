import type { CompletionFunction, CompletionRelation, CompletionSchema } from '../../../models/schema/completion/completionSchema';
import { quoteIdentifier } from './sqlIdentifiers';
import type { StatementTable } from './statementTables';

export type SuggestionKind = 'column' | 'table' | 'view' | 'schema' | 'function' | 'keyword';

export interface Suggestion {
  label: string;        // the bare name
  kind: SuggestionKind;
  insertText: string;   // quoted and, where needed, schema-qualified
  detail: string;       // column: its type; table/view: "schema · table"; function: "schema · function"; schema: "schema"
  sortText: string;     // group digit + lower-cased label: 1 column, 2 table/view, 3 schema, 4 function, 5 keyword
}

// What the parser says fits at the cursor, reduced to what this module needs.
export interface CursorContext {
  wantsRelations: boolean;
  wantsColumns: boolean;
  wantsFunctions: boolean;
  keywords: string[];
  // Typed directly before the cursor, see dottedPrefix.
  dotted: string[] | null;
  // The statement's tables: the parser's first, then the fallback's that are not among them.
  tables: StatementTable[];
  // True when a typed space opened the list.
  openedBySpace: boolean;
}

// The sort groups: what the user most likely wants first, keywords last.
const GROUP: Record<SuggestionKind, number> = { column: 1, table: 2, view: 2, schema: 3, function: 4, keyword: 5 };

function suggestion(kind: SuggestionKind, label: string, insertText: string, detail: string): Suggestion {
  return { label, kind, insertText, detail, sortText: `${GROUP[kind]}${label.toLowerCase()}` };
}

// The relation a name in the statement means: with a schema, that one; without, the first match along the search
// path, then any schema. Names compare exactly (they arrive unquoted and folded).
export function findRelation(schema: CompletionSchema, table: { schema: string | null; name: string }): CompletionRelation | null {
  if (table.schema !== null) {
    return schema.relations.find(r => r.schema === table.schema && r.name === table.name) ?? null;
  }
  for (const searched of schema.searchPath) {
    const found = schema.relations.find(r => r.schema === searched && r.name === table.name);
    if (found) {
      return found;
    }
  }
  return schema.relations.find(r => r.name === table.name) ?? null;
}

function columnsOf(relation: CompletionRelation): Suggestion[] {
  return relation.columns.map(c => suggestion('column', c.name, quoteIdentifier(c.name), c.dataType));
}

// A name outside the search path has to say which schema it lives in.
function qualified(schema: CompletionSchema, name: string, inSchema: string): string {
  return schema.searchPath.includes(inSchema)
    ? quoteIdentifier(name)
    : `${quoteIdentifier(inSchema)}.${quoteIdentifier(name)}`;
}

function relationSuggestion(schema: CompletionSchema, relation: CompletionRelation, withSchema: boolean): Suggestion {
  return suggestion(
    relation.kind, relation.name,
    withSchema ? qualified(schema, relation.name, relation.schema) : quoteIdentifier(relation.name),
    `${relation.schema} · ${relation.kind}`);
}

function functionSuggestion(schema: CompletionSchema, fn: CompletionFunction, withSchema: boolean): Suggestion {
  // The name only: the user types the brackets, and the arguments are not known here.
  return suggestion(
    'function', fn.name,
    withSchema ? qualified(schema, fn.name, fn.schema) : quoteIdentifier(fn.name),
    `${fn.schema} · ${fn.kind}`);
}

// What a single word before a dot can mean: an alias or table of the statement, a schema, or a relation.
function afterOneName(schema: CompletionSchema, name: string, tables: StatementTable[]): Suggestion[] {
  const named = tables.find(t => t.alias === name) ?? tables.find(t => t.alias === null && t.name === name) ?? tables.find(t => t.name === name);
  if (named) {
    const relation = findRelation(schema, named);
    if (relation) {
      return columnsOf(relation);
    }
  }
  if (schema.schemas.includes(name)) {
    return [
      ...schema.relations.filter(r => r.schema === name).map(r => relationSuggestion(schema, r, false)),
      ...schema.functions.filter(f => f.schema === name).map(f => functionSuggestion(schema, f, false)),
    ];
  }
  const relation = findRelation(schema, { schema: null, name });
  return relation ? columnsOf(relation) : [];
}

function afterDot(schema: CompletionSchema | null, context: CursorContext): Suggestion[] {
  const dotted = context.dotted;
  if (!schema || !dotted) {
    return [];
  }
  if (dotted.length === 1) {
    return afterOneName(schema, dotted[0], context.tables);
  }
  if (dotted.length === 2) {
    const relation = findRelation(schema, { schema: dotted[0], name: dotted[1] });
    return relation ? columnsOf(relation) : [];
  }
  return [];
}

// The columns of every table of the statement. A column name more than one of them has is inserted qualified, as
// `alias.column` (or `table.column` without an alias), because the bare name would be ambiguous.
function columnsOfStatement(schema: CompletionSchema, tables: StatementTable[]): Suggestion[] {
  // The parser and the fallback can both name the same table; it counts once.
  const seen = new Set<string>();
  const resolved = tables
    .map(table => ({ table, relation: findRelation(schema, table) }))
    .filter((entry): entry is { table: StatementTable; relation: CompletionRelation } => {
      if (entry.relation === null) {
        return false;
      }
      const key = `${entry.relation.schema}\u0000${entry.relation.name}\u0000${entry.table.alias ?? ''}`;
      return !seen.has(key) && !!seen.add(key);
    });
  const counts = new Map<string, number>();
  for (const { relation } of resolved) {
    for (const column of relation.columns) {
      counts.set(column.name, (counts.get(column.name) ?? 0) + 1);
    }
  }
  return resolved.flatMap(({ table, relation }) => relation.columns.map(column => {
    if ((counts.get(column.name) ?? 0) < 2) {
      return suggestion('column', column.name, quoteIdentifier(column.name), column.dataType);
    }
    const qualifier = table.alias ?? table.name;
    return suggestion('column', column.name, `${quoteIdentifier(qualifier)}.${quoteIdentifier(column.name)}`,
      `${column.dataType} · ${qualifier}`);
  }));
}

function withoutDuplicates(suggestions: Suggestion[]): Suggestion[] {
  const seen = new Set<string>();
  return suggestions.filter(s => {
    const key = `${s.kind}\u0000${s.insertText}`;
    if (seen.has(key)) {
      return false;
    }
    seen.add(key);
    return true;
  });
}

export function buildSuggestions(schema: CompletionSchema | null, context: CursorContext): Suggestion[] {
  if (context.dotted !== null) {
    // After a dot only what belongs to the name in front of it; keywords would be noise.
    return withoutDuplicates(afterDot(schema, context));
  }

  const { wantsColumns, wantsRelations, wantsFunctions } = context;
  // A typed space only opens the list where a name fits; anywhere else it would pop up on every word.
  if (context.openedBySpace && !wantsColumns && !wantsRelations && !wantsFunctions) {
    return [];
  }

  const suggestions: Suggestion[] = [];
  if (schema) {
    if (wantsColumns) {
      suggestions.push(...columnsOfStatement(schema, context.tables));
    }
    if (wantsRelations) {
      suggestions.push(...schema.relations.map(r => relationSuggestion(schema, r, true)));
      suggestions.push(...schema.schemas.map(s => suggestion('schema', s, quoteIdentifier(s), 'schema')));
    }
    if (wantsFunctions) {
      suggestions.push(...schema.functions.map(f => functionSuggestion(schema, f, true)));
    }
  }
  suggestions.push(...context.keywords.map(k => suggestion('keyword', k, k, 'keyword')));
  return withoutDuplicates(suggestions);
}

import type { CompletionFunction, CompletionRelation, CompletionSchema } from '../../../models/schema/completion/completionSchema';
import { quoteIdentifier } from './sqlIdentifiers';
import type { StatementTable } from './statementTables';

export type SuggestionKind = 'column' | 'table' | 'view' | 'schema' | 'function' | 'variable' | 'keyword';

export interface Suggestion {
  label: string;        // the bare name
  kind: SuggestionKind;
  insertText: string;   // quoted and, where needed, schema-qualified
  detail: string;       // column: its type; table/view: "schema · table"; function: "schema · function"; schema: "schema"
  sortText: string;     // group digit + lower-cased label: 1 column, 2 table/view, 3 schema, 4 function or variable, 5 keyword
  filterText?: string;  // what the typed text is matched with; the label when left out
  // Where the object's schema stands in the search path; its length when it isn't on it. Not after a dot.
  place?: number;
}

// How a server type's SQL treats names.
export interface NameRules {
  quote: (name: string) => string;
  // Names with the same key are the same name.
  key: (name: string) => string;
  // A function is called with its schema even when that is on the search path (SQL Server's scalar functions).
  functionsNeedSchema: boolean;
  // A function doesn't hide a table of the same name in a later schema, nor the other way round.
  functionsApart: boolean;
  // Whether a plain name can mean one of the server's own tables or views, which aren't in the list, instead of this one.
  maybeSystem?: (schema: CompletionSchema, relation: CompletionRelation) => boolean;
}

// Names compare exactly: they arrive unquoted and folded.
const POSTGRES_NAMES: NameRules = {
  quote: quoteIdentifier,
  key: name => name,
  functionsNeedSchema: false,
  functionsApart: true,
  // PostgreSQL looks in pg_catalog first, unless the search path gives it another place. All its tables and views begin
  // with pg_.
  maybeSystem: ({ searchPath }, { schema, name }) =>
    name.startsWith('pg_') && searchPath.indexOf('pg_catalog') < searchPath.indexOf(schema),
};

// What the parser says fits at the cursor, reduced to what this module needs.
export interface CursorContext {
  wantsRelations: boolean;
  wantsColumns: boolean;
  // Only a column's own name may stand here, without its table's: UPDATE ... SET title, INSERT INTO film (title. Left out: false.
  bareColumns?: boolean;
  wantsFunctions: boolean;
  keywords: string[];
  // Typed directly before the cursor, see dottedPrefix.
  dotted: string[] | null;
  // The statement's tables: the parser's first, then the fallback's that are not among them.
  tables: StatementTable[];
  // True when a typed space opened the list.
  openedBySpace: boolean;
  // What fits here (SQL Server). Left out: every function does.
  fitting?: FittingObjects;
}

export interface FittingObjects {
  // Which of the schema's functions.
  kinds: ReadonlySet<CompletionFunction['kind']>;
  // Whether tables and views fit too.
  relations: boolean;
  // The name being typed where an object is named (after FROM, EXEC, DROP TABLE). Before its dot stands a schema, not a
  // table. An object of exactly this name is offered whatever its kind: without it, Enter would take another object.
  // null: not such a place.
  naming: string | null;
}

// The sort groups: what the user most likely wants first, keywords last.
const GROUP: Record<SuggestionKind, number> = { column: 1, table: 2, view: 2, schema: 3, function: 4, variable: 4, keyword: 5 };

export function suggestion(kind: SuggestionKind, label: string, insertText: string, detail: string): Suggestion {
  return { label, kind, insertText, detail, sortText: `${GROUP[kind]}${label.toLowerCase()}` };
}

// The first item that matches, by exactly the same name if there is one: a case-sensitive database can have Film and film.
function firstMatch<T>(items: readonly T[], names: NameRules, matches: (item: T, same: (a: string | null, b: string) => boolean) => boolean): T | undefined {
  return items.find(item => matches(item, (a, b) => a === b))
    ?? items.find(item => matches(item, (a, b) => a !== null && names.key(a) === names.key(b)));
}

// The relation a name in the statement means: with a schema, that one; without, the first match along the search
// path, then any schema.
export function findRelation(
  schema: CompletionSchema, table: { schema: string | null; name: string }, names: NameRules = POSTGRES_NAMES,
): CompletionRelation | null {
  const { schema: inSchema, name } = table;
  if (inSchema !== null) {
    return firstMatch(schema.relations, names, (r, same) => same(r.schema, inSchema) && same(r.name, name)) ?? null;
  }
  for (const searched of schema.searchPath) {
    const found = firstMatch(schema.relations, names, (r, same) => r.schema === searched && same(r.name, name));
    if (found) {
      return found;
    }
    if (!names.functionsApart && schema.functions.some(f => f.schema === searched && names.key(f.name) === names.key(name))) {
      // A synonym or a function, whose columns aren't known.
      return null;
    }
  }
  return firstMatch(schema.relations, names, (r, same) => same(r.name, name)) ?? null;
}

export function columnsOf(relation: CompletionRelation, names: NameRules): Suggestion[] {
  return relation.columns.map(c => suggestion('column', c.name, names.quote(c.name), c.dataType));
}

// A name outside the search path has to say which schema it lives in.
function qualified(schema: CompletionSchema, name: string, inSchema: string, names: NameRules, always = false): string {
  return schema.searchPath.includes(inSchema) && !always
    ? names.quote(name)
    : `${names.quote(inSchema)}.${names.quote(name)}`;
}

type SchemaObject = CompletionRelation | CompletionFunction;
// By pathKey, the object a plain name means: the first along the search path. PostgreSQL's functions can share a name and
// differ in their arguments, which aren't known here: the first is what the name means unless only a later one takes them.
type PathObjects = ReadonlyMap<string, SchemaObject>;

function pathKey(object: SchemaObject, names: NameRules): string {
  const group = names.functionsApart && !('columns' in object) ? 'function' : '';
  return `${group}\u0000${names.key(object.name)}`;
}

function pathObjects(schema: CompletionSchema, names: NameRules): PathObjects {
  const found = new Map<string, SchemaObject>();
  for (const searched of schema.searchPath) {
    for (const object of [...schema.relations, ...schema.functions]) {
      if (object.schema === searched && !found.has(pathKey(object, names))) {
        found.set(pathKey(object, names), object);
      }
    }
  }
  return found;
}

// The object of another schema that a plain name would mean instead of this one.
function hiddenBy(object: SchemaObject, names: NameRules, path: PathObjects): SchemaObject | null {
  const first = path.get(pathKey(object, names));
  return first && first.schema !== object.schema ? first : null;
}

// Says where an object stands among those with the same name, see inTypedOrder in tsqlSuggestions.ts and postgresOrder.ts.
function inPathOrder(item: Suggestion, schema: CompletionSchema, object: SchemaObject, names: NameRules, path: PathObjects): Suggestion {
  const place = schema.searchPath.indexOf(object.schema);
  const ordered = { ...item, place: place < 0 ? schema.searchPath.length : place };
  const first = hiddenBy(object, names, path);
  // Matched as the first one is: the editor prefers a name in the very case that was typed, whatever the sort order.
  return first && first.name !== object.name ? { ...ordered, filterText: first.name } : ordered;
}

// Without the schema (path left out) after a schema's dot.
function relationSuggestion(schema: CompletionSchema, relation: CompletionRelation, names: NameRules, path?: PathObjects): Suggestion {
  const detail = `${relation.schema} · ${relation.kind}`;
  if (path === undefined) {
    return suggestion(relation.kind, relation.name, names.quote(relation.name), detail);
  }
  const needsSchema = hiddenBy(relation, names, path) !== null || !!names.maybeSystem?.(schema, relation);
  const insertText = qualified(schema, relation.name, relation.schema, names, needsSchema);
  return inPathOrder(suggestion(relation.kind, relation.name, insertText, detail), schema, relation, names, path);
}

function functionSuggestion(schema: CompletionSchema, fn: CompletionFunction, names: NameRules, path?: PathObjects): Suggestion {
  // The name only: the user types the brackets, and the arguments are not known here.
  const detail = `${fn.schema} · ${fn.kind}`;
  // Among the tables: usually it stands for one, and one it hides must not come first.
  const kind = fn.kind === 'synonym' ? 'table' : 'function';
  if (path === undefined) {
    return suggestion(kind, fn.name, names.quote(fn.name), detail);
  }
  const needsSchema = (names.functionsNeedSchema && fn.kind === 'function') || hiddenBy(fn, names, path) !== null;
  return inPathOrder(suggestion(kind, fn.name, qualified(schema, fn.name, fn.schema, names, needsSchema), detail), schema, fn, names, path);
}

// Whether this is the very object being named, see FittingObjects.naming.
function isNamed(object: SchemaObject, fitting: FittingObjects, names: NameRules): boolean {
  return fitting.naming !== null && fitting.naming !== '' && names.key(object.name) === names.key(fitting.naming);
}

function functionsFor(schema: CompletionSchema, { fitting }: CursorContext, names: NameRules): CompletionFunction[] {
  return fitting ? schema.functions.filter(f => fitting.kinds.has(f.kind) || isNamed(f, fitting, names)) : schema.functions;
}

function relationsFor(schema: CompletionSchema, { fitting }: CursorContext, names: NameRules): CompletionRelation[] {
  return !fitting || fitting.relations ? schema.relations : schema.relations.filter(r => isNamed(r, fitting, names));
}

// What a single word before a dot can mean: an alias or table of the statement, a schema, or a relation. Where an object is
// named, only a schema.
function afterOneName(schema: CompletionSchema, name: string, context: CursorContext, names: NameRules): Suggestion[] {
  const isNaming = typeof context.fitting?.naming === 'string';
  const tables = isNaming ? [] : context.tables;
  const named = firstMatch(tables, names, (t, same) => same(t.alias, name))
    ?? firstMatch(tables, names, (t, same) => t.alias === null && same(t.name, name))
    ?? firstMatch(tables, names, (t, same) => same(t.name, name));
  if (named) {
    const relation = findRelation(schema, named, names);
    if (relation) {
      return columnsOf(relation, names);
    }
  }
  const inSchema = firstMatch(schema.schemas, names, (s, same) => same(s, name));
  if (inSchema !== undefined) {
    return [
      ...relationsFor(schema, context, names).filter(r => r.schema === inSchema).map(r => relationSuggestion(schema, r, names)),
      ...functionsFor(schema, context, names).filter(f => f.schema === inSchema).map(f => functionSuggestion(schema, f, names)),
    ];
  }
  const relation = isNaming ? null : findRelation(schema, { schema: null, name }, names);
  return relation ? columnsOf(relation, names) : [];
}

function afterDot(schema: CompletionSchema | null, context: CursorContext, names: NameRules): Suggestion[] {
  const dotted = context.dotted;
  if (!schema || !dotted) {
    return [];
  }
  if (dotted.length === 1) {
    return afterOneName(schema, dotted[0], context, names);
  }
  if (dotted.length === 2 && typeof context.fitting?.naming !== 'string') {
    const relation = findRelation(schema, { schema: dotted[0], name: dotted[1] }, names);
    return relation ? columnsOf(relation, names) : [];
  }
  return [];
}

// The columns of every table of the statement. A column name more than one of them has is inserted qualified, as
// `alias.column` (or `table.column` without an alias), because the bare name would be ambiguous; not where only a bare name
// may stand.
function columnsOfStatement(schema: CompletionSchema, { tables, bareColumns }: CursorContext, names: NameRules): Suggestion[] {
  // The parser and the fallback can both name the same table; it counts once.
  const seen = new Set<string>();
  const resolved = tables
    .map(table => ({ table, relation: findRelation(schema, table, names) }))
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
      counts.set(names.key(column.name), (counts.get(names.key(column.name)) ?? 0) + 1);
    }
  }
  return resolved.flatMap(({ table, relation }) => relation.columns.map(column => {
    if (bareColumns || (counts.get(names.key(column.name)) ?? 0) < 2) {
      return suggestion('column', column.name, names.quote(column.name), column.dataType);
    }
    const qualifier = table.alias ?? table.name;
    return suggestion('column', column.name, `${names.quote(qualifier)}.${names.quote(column.name)}`,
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

export function buildSuggestions(schema: CompletionSchema | null, context: CursorContext, names: NameRules = POSTGRES_NAMES): Suggestion[] {
  if (context.dotted !== null) {
    // After a dot only what belongs to the name in front of it; keywords would be noise.
    return withoutDuplicates(afterDot(schema, context, names));
  }

  const { wantsColumns, wantsRelations, wantsFunctions } = context;
  // A typed space only opens the list where a name fits; anywhere else it would pop up on every word.
  if (context.openedBySpace && !wantsColumns && !wantsRelations && !wantsFunctions) {
    return [];
  }

  const suggestions: Suggestion[] = [];
  if (schema) {
    const path = pathObjects(schema, names);
    if (wantsColumns) {
      suggestions.push(...columnsOfStatement(schema, context, names));
    }
    if (wantsRelations || context.fitting?.naming) {
      suggestions.push(...relationsFor(schema, context, names).map(r => relationSuggestion(schema, r, names, path)));
    }
    if (wantsRelations) {
      suggestions.push(...schema.schemas.map(s => suggestion('schema', s, names.quote(s), 'schema')));
    }
    if (wantsFunctions) {
      suggestions.push(...functionsFor(schema, context, names).map(f => functionSuggestion(schema, f, names, path)));
    }
  }
  suggestions.push(...context.keywords.map(k => suggestion('keyword', k, k, 'keyword')));
  return withoutDuplicates(suggestions);
}

// The list for a SQLite tab: what sqliteContext.ts says fits at the cursor, filled with the file's names and SQLite's own functions.
import type { CompletionRelation, CompletionSchema } from '../../../../models/schema/completion/completionSchema';
import { buildSuggestions, columnsOf, findRelation, suggestion, type CursorContext, type NameRules, type Suggestion } from '../completionItems';
import type { SqliteCursor } from './sqliteContext';
import { closingQuote } from './sqliteTokens';
import { quoteSqliteIdentifier, SQLITE_FUNCTIONS, SQLITE_TABLE_FUNCTIONS, SQLITE_TYPES, sqliteNameKey } from './sqliteWords';

const NAMES: NameRules = { quote: quoteSqliteIdentifier, key: sqliteNameKey, functionsNeedSchema: false, functionsApart: true };

// No table of the file has this schema, so json_each(…) is never taken for one of them.
const TABLE_FUNCTIONS = '';
const tableFunctions: CompletionRelation[] = [...SQLITE_TABLE_FUNCTIONS].map(([name, columns]) => ({
  schema: TABLE_FUNCTIONS, name, kind: 'table', columns: columns.map(column => ({ name: column, dataType: '' })),
}));

// How the editor is to order the list, as inTypedOrder in tsqlSuggestions.ts, which explains it: every item that begins with what is typed is
// matched as if it were written that way, so that sortText decides. A name typed in full comes first, so Enter never takes a longer one.
function inTypedOrder(items: Suggestion[], { typed, quote }: SqliteCursor): Suggestion[] {
  const typedKey = sqliteNameKey(typed);
  return items.map(item => {
    const isWhole = typed !== '' && sqliteNameKey(item.label) === typedKey;
    const matched = sqliteNameKey(item.label).startsWith(typedKey) ? typed + item.label.slice(typed.length) : item.label;
    // The quote that opened the name is part of what the editor matches.
    const close = quote && closingQuote(quote);
    return {
      ...item,
      sortText: isWhole ? `0${item.insertText === typed ? 0 : 1}${item.sortText}` : item.sortText,
      filterText: quote && close ? quote + matched.split(close).join(close + close) : matched,
    };
  });
}

// openedBySpace: a typed space opened the list, not a letter or Ctrl+Space.
export function buildSqliteSuggestions(schema: CompletionSchema | null, cursor: SqliteCursor, openedBySpace: boolean): Suggestion[] {
  return inTypedOrder(suggestionsAt(schema, cursor, openedBySpace), cursor);
}

function suggestionsAt(schema: CompletionSchema | null, cursor: SqliteCursor, openedBySpace: boolean): Suggestion[] {
  const { position, dotted, typed } = cursor;
  // Inside an open quote a space is part of the name.
  const bySpace = openedBySpace && cursor.quote === null;
  if (bySpace && !cursor.opensOnSpace) {
    return [];
  }

  if (position === 'ownColumn') {
    const relation = schema && cursor.own && dotted === null ? findRelation(schema, cursor.own, NAMES) : null;
    return relation ? columnsOf(relation, NAMES) : [];
  }

  const isExpression = position === 'expression';
  const isSource = position === 'source';
  const context: CursorContext = {
    wantsRelations: position === 'relation' || isSource,
    wantsColumns: isExpression || position === 'joinColumn',
    bareColumns: position === 'joinColumn',
    // The file has none, and SQLite's own are added below.
    wantsFunctions: false,
    keywords: cursor.keywords,
    dotted,
    tables: cursor.tables.map(({ schema: inSchema, name, alias, isCall }) => ({ schema: isCall ? TABLE_FUNCTIONS : inSchema, name, alias })),
    openedBySpace: bySpace,
  };
  // The functions only where their columns are looked up: they aren't among the tables of main.
  const known = schema && !context.wantsRelations ? { ...schema, relations: [...schema.relations, ...tableFunctions] } : schema;
  // One schema for all: nobody needs to read or choose it.
  const suggestions = buildSuggestions(known, context, NAMES)
    .filter(item => item.kind !== 'schema')
    // In front of the keywords, whose sortText begins with 5.
    .map(item => cursor.typesFirst && SQLITE_TYPES.includes(item.label.toUpperCase()) ? { ...item, sortText: `4${item.sortText}` } : item)
    .map(item => ({ ...item, detail: item.detail.replace(item.kind === 'column' ? /^ · / : /^main · /, '') }));
  if (dotted !== null) {
    return suggestions;
  }
  if (bySpace && isExpression && !suggestions.some(item => item.kind === 'column')) {
    // No table yet: functions and keywords alone aren't worth a list nobody asked for.
    return [];
  }

  // In capitals where the typed word is, as the keywords.
  const isUpper = /^\p{Lu}/u.test(typed);
  const functions = cursor.quote !== null ? [] : isExpression ? SQLITE_FUNCTIONS : isSource ? [...SQLITE_TABLE_FUNCTIONS.keys()] : [];
  return [
    ...cursor.localTables.map(({ name, detail }) => suggestion('table', name, quoteSqliteIdentifier(name), detail)),
    ...suggestions,
    ...(isExpression ? cursor.rows : []).map(({ name, detail }) => suggestion('variable', name, name, detail)),
    // The name only, as for the other database types: the user types the brackets.
    ...functions.map(name => isUpper ? name.toUpperCase() : name.toLowerCase())
      .map(name => suggestion('function', name, name, isSource ? 'table function' : 'function')),
  ];
}

// The list for an Oracle tab: what oracleContext.ts says fits at the cursor, filled with the open schema's names and Oracle's own functions.
import type { CompletionFunction, CompletionSchema } from '../../../../models/schema/completion/completionSchema';
import {
  buildSuggestions, columnsOf, findRelation, suggestion, type CursorContext, type NameRules, type Suggestion,
} from '../completionItems';
import type { OracleCursor, OraclePosition } from './oracleContext';
import { ORACLE_FUNCTIONS } from './oracleWords';

// Which of the schema's procedures, functions and packages fit. Not those that aren't here: none do.
const KINDS: Partial<Record<OraclePosition, ReadonlySet<CompletionFunction['kind']>>> = {
  expression: new Set(['function', 'package'] as const),
  call: new Set(['procedure', 'package'] as const),
  object: new Set(['function', 'package', 'procedure'] as const),
  procedure: new Set(['procedure'] as const),
  function: new Set(['function'] as const),
  package: new Set(['package'] as const),
};
const NONE: ReadonlySet<CompletionFunction['kind']> = new Set();

// Names compare exactly: the reader gives them as the server keeps them, FILM for film. Which ones need quotes the server says; a name of the
// statement's own (an alias) is written as it stands there.
function namesOf(schema: CompletionSchema | null, cursor: OracleCursor): NameRules {
  const inQuotes = new Set(schema?.namesInQuotes);
  const written = new Map(cursor.position === 'expression' ? cursor.tables.map(table => [table.alias ?? table.name, table.written]) : []);
  return {
    quote: name => written.get(name) ?? (inQuotes.has(name) ? `"${name}"` : name),
    key: name => name,
    functionsNeedSchema: false,
    functionsApart: false,
  };
}

// How the editor is to order the list, as inTypedOrder in tsqlSuggestions.ts, which explains it: every item that begins with what is typed is
// matched as if it were written that way, so that sortText decides. A name typed in full comes first, so Enter never takes a longer one, and
// stays as it was typed: film is FILM. Among names that differ only in case, the one that the text means.
function inTypedOrder(items: Suggestion[], { typed, quote }: OracleCursor): Suggestion[] {
  const typedLow = typed.toLowerCase();
  const meant = quote === null ? typed.toUpperCase() : typed;
  return items.map(item => {
    const { label } = item;
    const isWord = item.kind === 'keyword' || item.kind === 'variable';
    const isWhole = typed !== '' && (label === meant || (isWord && label.toUpperCase() === meant));
    const insertText = isWhole && quote === null && item.insertText === label ? typed : item.insertText;
    const matched = label.toLowerCase().startsWith(typedLow) ? typed + label.slice(typed.length) : label;
    return {
      ...item,
      insertText,
      sortText: isWhole ? `0${insertText === typed ? 0 : 1}${item.sortText}` : `${item.sortText} ${label.startsWith(meant) ? 0 : 1}`,
      // The quote that opened the name is part of what the editor matches.
      filterText: quote ? quote + matched : matched,
    };
  });
}

// openedBySpace: a typed space opened the list, not a letter or Ctrl+Space.
export function buildOracleSuggestions(schema: CompletionSchema | null, cursor: OracleCursor, openedBySpace: boolean): Suggestion[] {
  return inTypedOrder(suggestionsAt(schema, cursor, openedBySpace), cursor);
}

// What can be called in the package that the names before the dot mean: rentals.|, sakila.rentals.|. null: they mean none.
function membersOf(schema: CompletionSchema, { dotted, tables, position }: OracleCursor, names: NameRules): Suggestion[] | null {
  if (dotted === null || dotted.length > 2 || (dotted.length === 2 && !schema.schemas.includes(dotted[0]))) {
    return null;
  }
  const name = dotted[dotted.length - 1];
  if (dotted.length === 1 && tables.some(table => (table.alias ?? table.name) === name)) {
    return null;
  }
  const found = schema.functions.find(object => object.kind === 'package' && object.name === name);
  if (!found) {
    return null;
  }
  // A procedure has no value, so only a statement can be one.
  return (position === 'expression' || position === 'source' || position === 'call' ? found.members ?? [] : [])
    .filter(member => position === 'call' || member.kind === 'function')
    .map(member => suggestion('function', member.name, names.quote(member.name), member.kind));
}

function suggestionsAt(schema: CompletionSchema | null, cursor: OracleCursor, openedBySpace: boolean): Suggestion[] {
  const { position, dotted, typed, quote } = cursor;
  // Inside an open quote a space is part of the name.
  const bySpace = openedBySpace && quote === null;
  if (bySpace && !cursor.opensOnSpace) {
    return [];
  }

  const names = namesOf(schema, cursor);
  if (position === 'ownColumn' && dotted === null) {
    const relation = schema && cursor.own ? findRelation(schema, cursor.own, names) : null;
    return relation ? columnsOf(relation, names) : [];
  }
  const members = schema && membersOf(schema, cursor, names);
  if (members) {
    return members;
  }

  const isExpression = position === 'expression' || (position === 'ownColumn' && dotted !== null);
  const kinds = KINDS[position] ?? NONE;
  const context: CursorContext = {
    wantsRelations: position === 'relation' || position === 'source' || position === 'object' || (position === 'type' && cursor.inBlock),
    wantsColumns: isExpression || position === 'joinColumn',
    bareColumns: position === 'joinColumn',
    wantsFunctions: kinds.size > 0,
    fitting: { kinds, relations: !['call', 'procedure', 'function', 'package'].includes(position), naming: null },
    keywords: cursor.keywords,
    dotted,
    tables: cursor.tables.map(({ schema: inSchema, name, alias }) => ({ schema: inSchema, name, alias })),
    openedBySpace: bySpace,
  };
  // One schema for all: nobody needs to read or choose it.
  const prefix = `${schema?.schemas[0]} · `;
  const suggestions = buildSuggestions(schema, context, names)
    .filter(item => item.kind !== 'schema')
    .map(item => item.detail.startsWith(prefix) ? { ...item, detail: item.detail.slice(prefix.length) } : item);
  if (dotted !== null) {
    return suggestions;
  }
  if (bySpace && isExpression && !suggestions.some(item => item.kind === 'column')) {
    // No table yet: functions and keywords alone aren't worth a list nobody asked for.
    return [];
  }

  // In capitals where the typed word is, as the keywords.
  const isLow = /^\p{Ll}/u.test(typed);
  return [
    ...cursor.ctes.map(({ name, written }) => suggestion('table', name, written, 'common table expression')),
    ...suggestions,
    ...(isExpression || position === 'variable' || position === 'call' ? cursor.variables : [])
      .map(name => suggestion('variable', name.replace(/^"|"$/g, ''), name, 'variable')),
    // The name only, as for the other database types: the user types the brackets.
    ...(isExpression && quote === null ? ORACLE_FUNCTIONS : []).map(name => isLow ? name.toLowerCase() : name).map(name => suggestion('function', name, name, 'function')),
  ];
}

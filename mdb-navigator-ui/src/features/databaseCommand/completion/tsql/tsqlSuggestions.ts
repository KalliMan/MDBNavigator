// The list for a SQL Server tab: what tsqlContext.ts says fits at the cursor, filled with the database's names.
import type { CompletionSchema } from '../../../../models/schema/completion/completionSchema';
import {
  buildSuggestions, columnsOf, findRelation, suggestion, type CursorContext, type FittingObjects, type NameRules, type Suggestion,
} from '../completionItems';
import type { StatementTable } from '../statementTables';
import type { TsqlCursor, TsqlPosition } from './tsqlContext';
import type { TsqlTable } from './tsqlStatement';
import { quoteTsqlIdentifier } from './tsqlWords';

const ANY_CASE: NameRules = {
  quote: quoteTsqlIdentifier, key: name => name.toLowerCase(), functionsNeedSchema: true, functionsApart: false,
};
// The database's collation says whether Film and film are two tables.
const EXACT_CASE: NameRules = { ...ANY_CASE, key: name => name };

// For the names of databases, variables and temporary tables: those don't follow this database's collation.
const isSame = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

// Only this database's names are known, so a table of another one is left out.
function tablesHere(tables: TsqlTable[], schema: CompletionSchema | null): StatementTable[] {
  return tables
    .filter(table => table.database === null || (schema !== null && isSame(table.database, schema.databaseName)))
    .map(({ schema: inSchema, name, alias }) => ({ schema: inSchema, name, alias }));
}

// The names before the dots without this database's: sakila.dbo.film -> dbo.film. A schema left out (sakila..film) is the
// default one. null: the name is in another database.
function dottedHere(dotted: string[], schema: CompletionSchema): string[] | null {
  const namesDatabase = dotted.length > 2
    || (dotted.length === 2 && isSame(dotted[0], schema.databaseName) && !schema.schemas.some(name => isSame(name, dotted[0])));
  if (namesDatabase && !isSame(dotted[0], schema.databaseName)) {
    return null;
  }
  return (namesDatabase ? dotted.slice(1) : dotted).map(name => name === '' ? schema.searchPath[0] : name);
}

// How the editor is to order the list. It ranks by how well the letters match before it looks at sortText, and a letter in the
// very case that was typed counts more: left to itself it puts archive.invoice_2019 before Invoice once invoice is typed,
// and the keyword ties before the column Title. So every item that begins with what is typed is matched as if it were
// written that way; then they all match equally well and sortText decides. That holds for these letters only, so the list is
// asked for again at each one (incomplete in tsqlCompletionProvider.ts).
function inTypedOrder(items: Suggestion[], { typed, quote }: TsqlCursor, names: NameRules): Suggestion[] {
  const typedLow = typed.toLowerCase();
  return items.map(item => {
    const { label, place = 0 } = item;
    const begins = label.slice(0, typed.length).toLowerCase() === typedLow;
    const isWhole = typed !== '' && (item.kind === 'keyword' ? label.toLowerCase() === typedLow : names.key(label) === names.key(typed));
    // A name typed in full comes first, so Enter never takes a longer one: what needs no change, then what the plain name
    // means. Others by group and name; among those called the same, the one written as typed if case tells them apart, then
    // the search path.
    const sortText = isWhole
      ? `0${item.insertText === typed ? 0 : 1}${place}${item.sortText}`
      : `${item.sortText} ${names === EXACT_CASE && !label.startsWith(typed) ? 1 : 0}${place}`;
    const matched = begins ? typed + label.slice(typed.length) : item.filterText ?? label;
    // The quote that opened the name is part of what the editor matches.
    const filterText = quote ? quote + matched.split(quote === '[' ? ']' : '"').join(quote === '[' ? ']]' : '""') : matched;
    return { ...item, sortText, filterText };
  });
}

const FUNCTIONS_ONLY: FittingObjects['kinds'] = new Set(['function'] as const);
// Where an object is named: what fits besides tables and views. A synonym can stand for any of them.
const OBJECT_KINDS: Partial<Record<TsqlPosition, FittingObjects['kinds']>> = {
  source: new Set(['function', 'synonym'] as const),
  relation: new Set(['synonym'] as const),
  procedure: new Set(['procedure', 'synonym'] as const),
  function: new Set(['function', 'synonym'] as const),
};

// openedBySpace: a typed space opened the list, not a letter or Ctrl+Space.
export function buildTsqlSuggestions(schema: CompletionSchema | null, cursor: TsqlCursor, openedBySpace: boolean): Suggestion[] {
  const names = schema?.caseSensitive ? EXACT_CASE : ANY_CASE;
  return inTypedOrder(suggestionsAt(schema, cursor, openedBySpace, names), cursor, names);
}

function suggestionsAt(schema: CompletionSchema | null, cursor: TsqlCursor, openedBySpace: boolean, names: NameRules): Suggestion[] {
  const { position } = cursor;
  // Inside an open [ a space is part of the name.
  const bySpace = openedBySpace && cursor.quote === null;
  if (bySpace && !cursor.opensOnSpace) {
    return [];
  }

  if (position === 'insertColumn' && cursor.dotted === null) {
    const [target] = cursor.target ? tablesHere([cursor.target], schema) : [];
    const relation = schema && target ? findRelation(schema, target, names) : null;
    return relation ? columnsOf(relation, names) : [];
  }

  const dotted = cursor.dotted && schema ? dottedHere(cursor.dotted, schema) : cursor.dotted;
  if (cursor.dotted && !dotted) {
    return [];
  }
  const isObject = position in OBJECT_KINDS;
  const wantsRelations = position === 'relation' || position === 'source';
  const context: CursorContext = {
    wantsRelations,
    wantsColumns: position === 'expression',
    wantsFunctions: position === 'expression' || isObject,
    fitting: {
      kinds: OBJECT_KINDS[position] ?? FUNCTIONS_ONLY,
      relations: wantsRelations || !isObject,
      naming: isObject ? cursor.typed : null,
    },
    keywords: cursor.keywords,
    dotted,
    tables: tablesHere(cursor.tables, schema),
    openedBySpace: bySpace,
  };
  const suggestions = buildSuggestions(schema, context, names);
  if (dotted !== null) {
    // sakila. with nothing else of that name: the database's schemas.
    return suggestions.length === 0 && schema && dotted.length === 1 && isSame(dotted[0], schema.databaseName)
      ? schema.schemas.map(name => suggestion('schema', name, quoteTsqlIdentifier(name), 'schema'))
      : suggestions;
  }
  if (bySpace && position === 'expression' && !suggestions.some(item => item.kind === 'column')) {
    // No table yet: functions and keywords alone aren't worth a list nobody asked for.
    return [];
  }

  const localNames = cursor.localNames.map(({ name, detail }) =>
    suggestion('table', name, /^[@#]/.test(name) ? name : quoteTsqlIdentifier(name), detail));
  // A table variable is among the names already.
  const variables = position === 'expression' || cursor.typed.startsWith('@')
    ? cursor.variables.filter(name => !cursor.localNames.some(local => isSame(local.name, name)))
      .map(name => suggestion('variable', name, name, 'variable'))
    : [];
  return [...localNames, ...suggestions, ...variables];
}

// Completion for MySQL tabs (editor language mysql), as completionService.ts is for PostgreSQL: the library's worker runs the
// parser (with parserText as its preprocessCode) and hands over what fits at the cursor; this turns it into the list, with
// MySQL's names. It knows Monaco and the parser's types; mysqlText.ts reads the text, completionItems.ts makes the list.
import type { languages, editor, Position } from 'monaco-editor/esm/vs/editor/edcore.main';
import type { CompletionService, EntityContext, ICompletionItem } from 'monaco-sql-languages';
import type { CompletionFunction, CompletionSchema } from '../../../../models/schema/completion/completionSchema';
import { buildSuggestions, columnsOf, findRelation, type CursorContext, type NameRules, type Suggestion } from '../completionItems';
import { getCompletionSchema } from '../completionSchemaCache';
import { ITEM_KIND } from '../completionService';
import { editorTargetOf } from '../editorTargets';
import {
  dottedPrefix, followsChangedTable, inUsingList, insertTarget, namesProcedure, openBacktickRange, parserText, spaceOpensList, tableFromText,
  tablesInStatement,
} from './mysqlText';
import { quoteMySqlIdentifier, quoteMySqlRoutineName } from './mysqlWords';
import { mergeTables, statementAround, type StatementTable } from '../statementTables';

// Tables, views and databases compare by case only where the server keeps them apart (lower_case_table_names 0: Linux); the
// completion schema says so. Columns and routines never do, but two names that differ only in case can't both exist there.
// A function and a table can have the same name.
export function mysqlNames(caseSensitive: boolean): NameRules {
  return {
    quote: quoteMySqlIdentifier,
    key: caseSensitive ? name => name : name => name.toLowerCase(),
    functionsNeedSchema: false,
    functionsApart: true,
  };
}

const FUNCTIONS: ReadonlySet<CompletionFunction['kind']> = new Set(['function']);
const PROCEDURES: ReadonlySet<CompletionFunction['kind']> = new Set(['procedure']);

function toItem(suggestion: Suggestion, quote: { startColumn: number; endColumn: number } | null, lineNumber: number): ICompletionItem {
  const item: ICompletionItem = {
    label: suggestion.label,
    kind: ITEM_KIND[suggestion.kind],
    // A routine is never qualified here (one database), so its name alone; quoted where a call needs it (mysqlWords.ts).
    insertText: suggestion.kind === 'function' ? quoteMySqlRoutineName(suggestion.label) : suggestion.insertText,
    detail: suggestion.detail,
    sortText: suggestion.sortText,
    filterText: suggestion.filterText,
  };
  if (quote) {
    // From the backtick on, as for PostgreSQL's ": the insert text brings its own backticks where the name needs them.
    item.range = { startLineNumber: lineNumber, startColumn: quote.startColumn, endLineNumber: lineNumber, endColumn: quote.endColumn };
    item.filterText = '`' + suggestion.label.replace(/`/g, '``');
  }
  return item;
}

// The tables of the statement that holds the cursor, as the parser found them (see tablesFromEntities in completionService.ts).
function tablesFromEntities(entities: EntityContext[] | null): StatementTable[] {
  const tables: StatementTable[] = [];
  for (const entity of entities ?? []) {
    const type: string = entity.entityContextType;
    const statement = entity.belongStmt as EntityContext['belongStmt'] | undefined;
    const holdsCursor = statement?.isContainCaret || statement?.rootStmt?.isContainCaret;
    if ((type === 'table' || type === 'view') && holdsCursor) {
      const table = tableFromText(entity.text, entity._alias?.text ?? null);
      if (table) {
        tables.push(table);
      }
    }
  }
  return tables;
}

const sameTable = (a: StatementTable, b: StatementTable) => a.name === b.name && (a.schema ?? '') === (b.schema ?? '');

// The parser's tables with the text's own reading added, each table once:
// - A table the parser found is not added again from the text. The parser gives a derived table's alias to the table inside it
//   ("(select … from film) d" reads as film d), so the text's film, without an alias, would list every column twice, once as
//   d.film_id and once as film.film_id.
// - But in a multi-table UPDATE or DELETE the parser reports the tables without their aliases ("update film f join actor a" gives
//   film and actor), and the server refuses film.x for a table that has an alias (1054). There the text's table with its alias
//   replaces the parser's: only one without an alias, and only a table the text gives an alias to, so the derived table above
//   stays as it is.
function withTextsAliases(found: StatementTable[], fromText: StatementTable[]): StatementTable[] {
  const used = new Set<StatementTable>();
  const parsed = found.map(table => {
    if (table.alias !== null) {
      return table;
    }
    const withAlias = fromText.find(t => t.alias !== null && !used.has(t) && sameTable(t, table));
    if (!withAlias) {
      return table;
    }
    used.add(withAlias);
    return withAlias;
  });
  return mergeTables(parsed, fromText.filter(t => !found.some(f => sameTable(f, t))));
}

export const mysqlCompletionService: CompletionService = async (
  model: editor.IReadOnlyModel,
  position: Position,
  completionContext: languages.CompletionContext,
  suggestions,
  entities,
) => {
  const line = model.getLineContent(position.lineNumber);
  const lineBeforeCursor = line.slice(0, position.column - 1);
  const openedBySpace = completionContext.triggerCharacter === ' ';
  if (openedBySpace && !spaceOpensList(lineBeforeCursor)) {
    return [];
  }
  // Inside an open backtick only names fit, and they replace the text from the backtick on.
  const quote = openBacktickRange(line, position.column);
  // A typed backtick that isn't inside a name closed one (`My Table`|): the list would offer names after a finished name, and
  // Enter would put one there (`My Table`actor).
  if (completionContext.triggerCharacter === '`' && quote === null) {
    return [];
  }
  // The library calls this after its worker has answered, so the editor's text may be newer than the text the parser read
  // (letters typed meanwhile). From the parser's answer only entity.text is taken, never a position; every position here is the
  // editor's own, of now. parserText keeps its last answer, so this costs nothing when the library has just asked for the same text.
  const text = parserText(model.getValue());
  const offset = model.getOffsetAt(position);
  const textBeforeCursor = text.slice(0, offset);

  const target = editorTargetOf(model.uri.toString());
  let schema: CompletionSchema | null = null;
  if (target) {
    // A failed load is not an error here: completion falls back to keywords until the cache tries again.
    schema = await getCompletionSchema(target.connectionId, target.databaseName).catch(() => null);
  }
  const names = mysqlNames(schema?.caseSensitive ?? true);
  const toItems = (list: Suggestion[]) => list
    .filter(suggestion => !quote || suggestion.kind !== 'keyword')
    .map(suggestion => toItem(suggestion, quote, position.lineNumber));

  const dotted = dottedPrefix(lineBeforeCursor);
  // INSERT INTO film ( and REPLACE: the target's columns, by their own names.
  const insertInto = dotted === null ? insertTarget(textBeforeCursor) : null;
  if (insertInto) {
    const relation = schema ? findRelation(schema, insertInto, names) : null;
    return toItems(relation ? columnsOf(relation, names) : []);
  }

  const syntaxTypes = new Set<string>((suggestions?.syntax ?? []).map(s => s.syntaxContextType));
  if (syntaxTypes.has('table') && followsChangedTable(textBeforeCursor)) {
    return [];
  }
  // The parser gives a derived table's alias to the table inside it ("(select … from film) d" reads as film d), so the text's own
  // reading of the same film, without an alias, would list every column twice, once as d.film_id and once as film.film_id. A
  // table the parser found counts once.
  const tables = withTextsAliases(tablesFromEntities(entities), tablesInStatement(statementAround(text, offset)));
  // After CALL and the like the parser reports nothing: there, only procedures.
  const context: CursorContext = namesProcedure(textBeforeCursor)
    ? {
      wantsRelations: false, wantsColumns: false, wantsFunctions: true, keywords: [], dotted, tables: [], openedBySpace,
      fitting: { kinds: PROCEDURES, relations: false, naming: null },
    }
    : {
      wantsRelations: syntaxTypes.has('table') || syntaxTypes.has('view'),
      // As for PostgreSQL: where the parser names only a function, CASE among its keywords says that an expression fits.
      wantsColumns: syntaxTypes.has('column') || (syntaxTypes.has('function') && (suggestions?.keywords ?? []).includes('CASE')),
      // As PostgreSQL's: where the parser reports a column but no function, no expression fits, only a column's own name. Of those
      // places only JOIN ... USING (film_id) takes nothing else; after SET a qualified name is valid, and the only way to say which
      // table's column in a join (update film f join film_text t ... set f.film_id).
      bareColumns: syntaxTypes.has('column') && !syntaxTypes.has('function') && inUsingList(textBeforeCursor),
      wantsFunctions: syntaxTypes.has('function'),
      keywords: suggestions?.keywords ?? [],
      dotted,
      tables,
      openedBySpace,
      // A procedure can only be called, never stand in an expression.
      fitting: { kinds: FUNCTIONS, relations: true, naming: null },
    };
  return toItems(buildSuggestions(schema, context, names));
};

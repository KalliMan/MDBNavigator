// The only file of the completion code that knows Monaco and the parser's types: it turns what the library hands over
// (the parser's view of the cursor) into the plain input of completionItems.ts, and the answer back into Monaco items.
import { languages, type editor, type Position } from 'monaco-editor/esm/vs/editor/edcore.main';
import type { CompletionService, EntityContext, ICompletionItem } from 'monaco-sql-languages';
import type { CompletionSchema } from '../../../models/schema/completion/completionSchema';
import { buildSuggestions, type CursorContext, type Suggestion, type SuggestionKind } from './completionItems';
import { getCompletionSchema } from './completionSchemaCache';
import { editorTargetOf } from './editorTargets';
import { openQuoteRange, type OpenQuoteRange } from './openQuote';
import { inPostgresOrder } from './postgresOrder';
import {
  dottedPrefix, endsInCommentOrString, followsChangedTable, mergeTables, spaceOpensList, statementAround, tableFromText, tablesInStatement,
  type StatementTable,
} from './statementTables';

// Monaco's icons for each kind of name.
export const ITEM_KIND: Record<SuggestionKind, languages.CompletionItemKind> = {
  column: languages.CompletionItemKind.Field,
  table: languages.CompletionItemKind.Class,
  view: languages.CompletionItemKind.Interface,
  schema: languages.CompletionItemKind.Module,
  function: languages.CompletionItemKind.Function,
  variable: languages.CompletionItemKind.Variable,
  keyword: languages.CompletionItemKind.Keyword,
};

function toItem(suggestion: Suggestion, quote: OpenQuoteRange | null, lineNumber: number): ICompletionItem {
  const item: ICompletionItem = {
    label: suggestion.label,
    kind: ITEM_KIND[suggestion.kind],
    insertText: suggestion.insertText,
    detail: suggestion.detail,
    sortText: suggestion.sortText,
    filterText: suggestion.filterText,
    // No range: the library's adapter fills in the word before the cursor.
  };
  if (quote) {
    // Inside an open quote the text to replace starts at the quote, so the insert text's own quotes (it brings them
    // when the name needs them, and none when it doesn't) don't double up. Monaco matches what was typed, quote
    // included, against filterText.
    item.range = { startLineNumber: lineNumber, startColumn: quote.startColumn, endLineNumber: lineNumber, endColumn: quote.endColumn };
    item.filterText = `"${suggestion.label.replace(/"/g, '""')}`;
  }
  return item;
}

// The tables of the statement the cursor is in, as the parser found them (it reports every statement's entities).
// The names are compared as strings, not through the parser's EntityContextType enum: importing that enum would pull
// the whole parser into the main bundle, which only the worker needs. fromText: how the database type reads a name as written
// (tableFromText in statementTables.ts, and in mysqlText.ts for MySQL).
export function tablesFromEntities(
  entities: EntityContext[] | null, fromText: (text: string, alias: string | null) => StatementTable | null,
): StatementTable[] {
  const tables: StatementTable[] = [];
  for (const entity of entities ?? []) {
    const type: string = entity.entityContextType;
    // Missing for text the parser couldn't fit into a statement, whatever its type says; tablesInStatement covers that text.
    const statement = entity.belongStmt as EntityContext['belongStmt'] | undefined;
    const holdsCursor = statement?.isContainCaret || statement?.rootStmt?.isContainCaret;
    if ((type === 'table' || type === 'view') && holdsCursor) {
      const table = fromText(entity.text, entity._alias?.text ?? null);
      if (table) {
        tables.push(table);
      }
    }
  }
  return tables;
}

// The parameters are typed here with the bundled Monaco's own types: the library's CompletionService type refers to
// Monaco through a path TypeScript's linter can't follow, so its parameters would otherwise count as untyped.
export const completionService: CompletionService = async (
  model: editor.IReadOnlyModel,
  position: Position,
  completionContext: languages.CompletionContext,
  suggestions,
  entities,
) => {
  const lineBeforeCursor = model.getLineContent(position.lineNumber).slice(0, position.column - 1);
  // A typed space opens the list only right after a word that introduces a name; Ctrl+Space and letters are not
  // affected. Nothing is loaded for a space that opens nothing.
  if (completionContext.triggerCharacter === ' ' && !spaceOpensList(lineBeforeCursor)) {
    return [];
  }
  const textBeforeCursor = model.getValue().slice(0, model.getOffsetAt(position));
  // In a comment or a string nothing is offered, as in the SQL Server and SQLite tabs. The parser doesn't say that the cursor is
  // in one, and a . or a space typed there opens the list. (Ctrl+Space there still gets Monaco's words of the open tabs.)
  if (endsInCommentOrString(textBeforeCursor)) {
    return [];
  }

  const target = editorTargetOf(model.uri.toString());
  let schema: CompletionSchema | null = null;
  if (target) {
    // A failed load is not an error here: completion falls back to keywords until the cache tries again.
    schema = await getCompletionSchema(target.connectionId, target.databaseName).catch(() => null);
  }

  const syntaxTypes = new Set<string>((suggestions?.syntax ?? []).map(s => s.syntaxContextType));
  const keywords = suggestions?.keywords ?? [];
  // The parser still says that a table fits where its alias is typed: delete from film a, and Enter would insert actor. (Monaco
  // can still offer a word of the open tabs there.)
  if (syntaxTypes.has('table') && followsChangedTable(textBeforeCursor)) {
    return [];
  }
  const statement = statementAround(model.getValue(), model.getOffsetAt(position));
  const context: CursorContext = {
    wantsRelations: syntaxTypes.has('table') || syntaxTypes.has('view'),
    // In the conditions and new values of UPDATE, DELETE and MERGE the parser says only that a function fits, as after CALL,
    // DROP FUNCTION and JOIN. CASE among its keywords tells them apart: it begins an expression, and no function can have that name.
    wantsColumns: syntaxTypes.has('column') || (syntaxTypes.has('function') && keywords.includes('CASE')),
    // Where the parser reports a column but no function, no expression fits, only a column's own name.
    bareColumns: syntaxTypes.has('column') && !syntaxTypes.has('function'),
    wantsFunctions: syntaxTypes.has('function') || syntaxTypes.has('procedure'),
    keywords,
    dotted: dottedPrefix(lineBeforeCursor),
    // The parser can't read text that is still being typed; the pattern-based fallback covers that.
    tables: mergeTables(tablesFromEntities(entities, tableFromText), tablesInStatement(statement)),
    openedBySpace: completionContext.triggerCharacter === ' ',
  };
  // Inside an open quote only names fit, and they replace the text from the quote on; keywords are left out.
  const quote = openQuoteRange(model.getLineContent(position.lineNumber), position.column);
  return inPostgresOrder(buildSuggestions(schema, context))
    .filter(suggestion => !quote || suggestion.kind !== 'keyword')
    .map(suggestion => toItem(suggestion, quote, position.lineNumber));
};

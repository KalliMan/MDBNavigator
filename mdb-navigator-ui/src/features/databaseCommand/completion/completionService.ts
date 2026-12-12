// The only file of the completion code that knows Monaco and the parser's types: it turns what the library hands over
// (the parser's view of the cursor) into the plain input of completionItems.ts, and the answer back into Monaco items.
import { languages, type editor, type Position } from 'monaco-editor/esm/vs/editor/edcore.main';
import type { CompletionService, EntityContext, ICompletionItem } from 'monaco-sql-languages';
import type { CompletionSchema } from '../../../models/schema/completion/completionSchema';
import { buildSuggestions, type CursorContext, type Suggestion, type SuggestionKind } from './completionItems';
import { getCompletionSchema } from './completionSchemaCache';
import { editorTargetOf } from './editorTargets';
import { dottedPrefix, mergeTables, statementAround, tableFromText, tablesInStatement } from './statementTables';

// Monaco's icons for each kind of name.
const ITEM_KIND: Record<SuggestionKind, languages.CompletionItemKind> = {
  column: languages.CompletionItemKind.Field,
  table: languages.CompletionItemKind.Class,
  view: languages.CompletionItemKind.Interface,
  schema: languages.CompletionItemKind.Module,
  function: languages.CompletionItemKind.Function,
  keyword: languages.CompletionItemKind.Keyword,
};

function toItem(suggestion: Suggestion): ICompletionItem {
  return {
    label: suggestion.label,
    kind: ITEM_KIND[suggestion.kind],
    insertText: suggestion.insertText,
    detail: suggestion.detail,
    sortText: suggestion.sortText,
    // No range: the library's adapter fills in the word before the cursor.
  };
}

// The tables of the statement the cursor is in, as the parser found them (it reports every statement's entities).
// The names are compared as strings, not through the parser's EntityContextType enum: importing that enum would pull
// the whole parser into the main bundle, which only the worker needs.
function tablesFromEntities(entities: EntityContext[] | null): ReturnType<typeof tablesInStatement> {
  const tables: ReturnType<typeof tablesInStatement> = [];
  for (const entity of entities ?? []) {
    const type: string = entity.entityContextType;
    const holdsCursor = entity.belongStmt.isContainCaret || entity.belongStmt.rootStmt?.isContainCaret;
    if ((type === 'table' || type === 'view') && holdsCursor) {
      const table = tableFromText(entity.text, entity._alias?.text ?? null);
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
  const target = editorTargetOf(model.uri.toString());
  let schema: CompletionSchema | null = null;
  if (target) {
    // A failed load is not an error here: completion falls back to keywords, and the next call tries again.
    schema = await getCompletionSchema(target.connectionId, target.databaseName).catch(() => null);
  }

  const syntaxTypes = new Set<string>((suggestions?.syntax ?? []).map(s => s.syntaxContextType));
  const statement = statementAround(model.getValue(), model.getOffsetAt(position));
  const context: CursorContext = {
    wantsRelations: syntaxTypes.has('table') || syntaxTypes.has('view'),
    wantsColumns: syntaxTypes.has('column'),
    wantsFunctions: syntaxTypes.has('function') || syntaxTypes.has('procedure'),
    keywords: suggestions?.keywords ?? [],
    dotted: dottedPrefix(model.getLineContent(position.lineNumber).slice(0, position.column - 1)),
    // The parser can't read text that is still being typed; the pattern-based fallback covers that.
    tables: mergeTables(tablesFromEntities(entities), tablesInStatement(statement)),
    openedBySpace: completionContext.triggerCharacter === ' ',
  };
  return buildSuggestions(schema, context).map(toItem);
};

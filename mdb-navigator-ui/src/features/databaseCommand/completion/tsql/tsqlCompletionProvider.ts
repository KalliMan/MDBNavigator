// Completion for SQL Server tabs, whose editor language is Monaco's own `sql`. Like completionService.ts for PostgreSQL, it
// knows Monaco and nothing else does: tsqlContext.ts reads the text, tsqlSuggestions.ts makes the list.
import { languages, type editor, type Position } from 'monaco-editor/esm/vs/editor/edcore.main';
import type { CompletionSchema } from '../../../../models/schema/completion/completionSchema';
import { getCompletionSchema } from '../completionSchemaCache';
import { ITEM_KIND } from '../completionService';
import { editorTargetOf } from '../editorTargets';
import { readTsql } from './tsqlContext';
import { buildTsqlSuggestions } from './tsqlSuggestions';

async function provideCompletionItems(
  model: editor.ITextModel, position: Position, context: languages.CompletionContext,
): Promise<languages.CompletionList> {
  // Read before anything is awaited: the text can change meanwhile.
  const cursor = readTsql(model.getValue(), model.getOffsetAt(position));
  const openedBySpace = context.triggerCharacter === ' ';
  if (!cursor || (openedBySpace && !cursor.opensOnSpace && cursor.quote === null)) {
    return { suggestions: [] };
  }

  const target = editorTargetOf(model.uri.toString());
  // A failed load is not an error here: completion falls back to keywords until the cache tries again.
  const schema: CompletionSchema | null = target
    ? await getCompletionSchema(target.connectionId, target.databaseName).catch(() => null)
    : null;

  // From the start of the name, its [ or @ included, which Monaco's own idea of a word leaves out.
  const range = {
    startLineNumber: position.lineNumber, startColumn: position.column - cursor.typedLength,
    endLineNumber: position.lineNumber, endColumn: position.column + cursor.restLength,
  };
  return {
    // Asked for again at every letter: what is typed decides the order (inTypedOrder in tsqlSuggestions.ts), the keywords'
    // case, and whether a g becomes GO.
    incomplete: true,
    suggestions: buildTsqlSuggestions(schema, cursor, openedBySpace).map(item => ({
      label: item.label,
      kind: ITEM_KIND[item.kind],
      insertText: item.insertText,
      detail: item.detail,
      sortText: item.sortText,
      filterText: item.filterText,
      range,
    })),
  };
}

// exclusive: without it Monaco lists every word of the open tabs when this provider has nothing to offer, such as after a
// new alias, and Enter would insert one of them.
export function registerTsqlCompletion(): void {
  languages.registerCompletionItemProvider({ language: 'sql', exclusive: true }, {
    triggerCharacters: ['.', ' ', '[', '@', '#'],
    provideCompletionItems,
  });
}

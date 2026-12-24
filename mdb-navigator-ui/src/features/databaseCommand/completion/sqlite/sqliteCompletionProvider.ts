// Completion for SQLite tabs. As tsqlCompletionProvider.ts, which explains the parts: sqliteContext.ts reads the text, sqliteSuggestions.ts
// makes the list.
import { languages, type editor, type Position } from 'monaco-editor/esm/vs/editor/edcore.main';
import type { CompletionSchema } from '../../../../models/schema/completion/completionSchema';
import { getCompletionSchema } from '../completionSchemaCache';
import { ITEM_KIND } from '../completionService';
import { editorTargetOf } from '../editorTargets';
import { readSqlite } from './sqliteContext';
import { buildSqliteSuggestions } from './sqliteSuggestions';

const QUOTES = ['"', '`', '['];

async function provideCompletionItems(
  model: editor.ITextModel, position: Position, context: languages.CompletionContext,
): Promise<languages.CompletionList> {
  // Read before anything is awaited: the text can change meanwhile.
  const cursor = readSqlite(model.getValue(), model.getOffsetAt(position));
  const { triggerCharacter = '' } = context;
  const openedBySpace = triggerCharacter === ' ';
  if (!cursor || (cursor.quote === null && ((openedBySpace && !cursor.opensOnSpace) || QUOTES.includes(triggerCharacter)))) {
    // A quote opens the list where it starts a name, not where it ends one.
    return { suggestions: [] };
  }

  const target = editorTargetOf(model.uri.toString());
  // A failed load is not an error here: completion falls back to SQLite's own words until the cache tries again.
  const schema: CompletionSchema | null = target
    ? await getCompletionSchema(target.connectionId, target.databaseName).catch(() => null)
    : null;

  const range = {
    startLineNumber: position.lineNumber, startColumn: position.column - cursor.typedLength,
    endLineNumber: position.lineNumber, endColumn: position.column + cursor.restLength,
  };
  return {
    // Asked for again at every letter: what is typed decides the order and the words' case.
    incomplete: true,
    suggestions: buildSqliteSuggestions(schema, cursor, openedBySpace).map(item => ({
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

export function registerSqliteCompletion(): void {
  languages.registerCompletionItemProvider({ language: 'sqlite', exclusive: true }, {
    triggerCharacters: ['.', ' ', ...QUOTES],
    provideCompletionItems,
  });
}

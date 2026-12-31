// Completion for the editor languages whose text the app reads itself, without a parser: SQL Server's (tsql/tsqlCompletionProvider.ts),
// SQLite's (sqlite/sqliteCompletionProvider.ts), Oracle's (oracle/oracleCompletionProvider.ts) and MongoDB's (mongodb/mongoCompletionProvider.ts). Like completionService.ts for PostgreSQL, it knows Monaco, and nothing else of theirs does:
// a reader says what fits at the cursor, a builder makes the list.
import { languages, type editor, type Position } from 'monaco-editor/esm/vs/editor/edcore.main';
import type { CompletionSchema } from '../../../models/schema/completion/completionSchema';
import type { Suggestion } from './completionItems';
import { getCompletionSchema } from './completionSchemaCache';
import { ITEM_KIND } from './completionService';
import { editorTargetOf } from './editorTargets';
import type { TypedName } from './textAtCursor';

interface Cursor extends TypedName<string> {
  // A typed space may open the list here.
  opensOnSpace: boolean;
}

export interface TextCompletion<C extends Cursor> {
  language: string;
  triggerCharacters: string[];
  // Those of them that open the list only where they start a name, not where they end one.
  quotes?: string[];
  // null: nothing is offered at the offset.
  read: (text: string, offset: number) => C | null;
  // openedBySpace: a typed space opened the list, not a letter or Ctrl+Space.
  build: (schema: CompletionSchema | null, cursor: C, openedBySpace: boolean) => Suggestion[];
}

export function registerCompletion<C extends Cursor>({ language, triggerCharacters, quotes = [], read, build }: TextCompletion<C>): void {
  async function provideCompletionItems(
    model: editor.ITextModel, position: Position, context: languages.CompletionContext,
  ): Promise<languages.CompletionList> {
    // Read before anything is awaited: the text can change meanwhile.
    const cursor = read(model.getValue(), model.getOffsetAt(position));
    const { triggerCharacter = '' } = context;
    const openedBySpace = triggerCharacter === ' ';
    if (!cursor || (cursor.quote === null && ((openedBySpace && !cursor.opensOnSpace) || quotes.includes(triggerCharacter)))) {
      return { suggestions: [] };
    }

    const target = editorTargetOf(model.uri.toString());
    // A failed load is not an error here: completion falls back to the language's own words until the cache tries again.
    const schema: CompletionSchema | null = target
      ? await getCompletionSchema(target.connectionId, target.databaseName).catch(() => null)
      : null;

    // From the start of the name, its quote or @ included, which Monaco's own idea of a word leaves out.
    const range = {
      startLineNumber: position.lineNumber, startColumn: position.column - cursor.typedLength,
      endLineNumber: position.lineNumber, endColumn: position.column + cursor.restLength,
    };
    return {
      // Asked for again at every letter: what is typed decides the order (inTypedOrder in tsqlSuggestions.ts and sqliteSuggestions.ts), the
      // keywords' case, and for T-SQL whether a g becomes GO.
      incomplete: true,
      suggestions: build(schema, cursor, openedBySpace).map(item => ({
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

  // exclusive: without it Monaco lists every word of the open tabs when this provider has nothing to offer, such as after a new alias, and
  // Enter would insert one of them.
  languages.registerCompletionItemProvider({ language, exclusive: true }, { triggerCharacters, provideCompletionItems });
}

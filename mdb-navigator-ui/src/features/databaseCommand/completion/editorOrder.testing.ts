// For tests: puts a list in the order the editor shows it, with Monaco's own code (its first sort, its scoring of the typed
// letters and the comparison after that). A copy of one of them misses what the others do: Monaco looks at the case of the
// typed letters before it looks at sortText.
import type { Suggestion, SuggestionKind } from './completionItems';

interface EditorItem { completion: Suggestion }
interface SuggestModule {
  CompletionItem: new (position: object, completion: object, container: object, provider: object) => EditorItem;
  getSuggestionComparator: (snippets: number) => (a: EditorItem, b: EditorItem) => number;
}
interface ModelModule {
  CompletionModel: new (items: EditorItem[], column: number, line: object, wordDistance: object, options: object, snippets: string) => { items: EditorItem[] };
}

// Monaco's CompletionItemKind, as in ITEM_KIND (completionService.ts), which can't be imported without a browser.
const KIND: Record<SuggestionKind, number> = { column: 3, table: 5, view: 7, schema: 8, function: 1, variable: 4, keyword: 17 };

// The module asks for a browser while it loads, and for nothing afterwards: every property and every call gives the same thing.
async function loadMonaco(): Promise<SuggestModule & ModelModule> {
  const anything: object = new Proxy(function () { /* never runs */ }, {
    get: (_, name) => name === Symbol.toPrimitive ? () => '' : anything,
    apply: () => anything,
    construct: () => anything,
  });
  const browser = globalThis as unknown as Record<string | symbol, unknown>;
  browser.document = anything;
  browser.window = new Proxy(browser, { get: (target, name) => name in target ? target[name] : anything });
  try {
    const folder = 'monaco-editor/esm/vs/editor/contrib/suggest/browser';
    return {
      ...await import(/* @vite-ignore */ `${folder}/suggest.js`) as SuggestModule,
      ...await import(/* @vite-ignore */ `${folder}/completionModel.js`) as ModelModule,
    };
  } finally {
    delete browser.document;
    delete browser.window;
  }
}

export type EditorOrder = (items: Suggestion[], word: string) => Suggestion[];

// word: what the items replace, the quote that opened a name included.
export async function loadEditorOrder(): Promise<EditorOrder> {
  const { CompletionItem, CompletionModel, getSuggestionComparator } = await loadMonaco();
  return (items, word) => {
    const position = { lineNumber: 1, column: word.length + 1 };
    const range = { startLineNumber: 1, startColumn: 1, endLineNumber: 1, endColumn: position.column };
    const completions = items
      .map(item => new CompletionItem(position, { ...item, kind: KIND[item.kind], range, of: item }, {}, {}))
      .sort(getSuggestionComparator(1));
    const model = new CompletionModel(
      completions, position.column, { leadingLineContent: word, characterCountDelta: 0 }, { distance: () => 0 }, { filterGraceful: true }, 'inline');
    return model.items.map(({ completion }) => (completion as unknown as { of: Suggestion }).of);
  };
}

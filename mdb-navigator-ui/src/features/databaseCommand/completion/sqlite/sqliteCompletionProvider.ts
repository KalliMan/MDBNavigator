// Completion for SQLite tabs. As tsqlCompletionProvider.ts: sqliteContext.ts reads the text, sqliteSuggestions.ts makes the list, and
// completionProvider.ts hands it to the editor.
import { registerCompletion } from '../completionProvider';
import { readSqlite } from './sqliteContext';
import { buildSqliteSuggestions } from './sqliteSuggestions';

// A quote opens the list where it starts a name, not where it ends one.
const QUOTES = ['"', '`', '['];

export function registerSqliteCompletion(): void {
  registerCompletion({
    language: 'sqlite', triggerCharacters: ['.', ' ', ...QUOTES], quotes: QUOTES, read: readSqlite, build: buildSqliteSuggestions,
  });
}

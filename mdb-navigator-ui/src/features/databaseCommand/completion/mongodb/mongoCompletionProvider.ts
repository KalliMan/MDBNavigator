// Completion for MongoDB tabs. As sqliteCompletionProvider.ts: mongoContext.ts reads the text, mongoSuggestions.ts makes the list, and
// completionProvider.ts hands it to the editor.
import { registerCompletion } from '../completionProvider';
import { readMongo } from './mongoContext';
import { buildMongoSuggestions } from './mongoSuggestions';

// A quote opens the list where it starts a text, not where it ends one. Not { and [: Enter behind them makes a new line, and would take the
// first name instead.
const QUOTES = ['"', "'"];

export function registerMongoCompletion(): void {
  registerCompletion({ language: 'mongodb', triggerCharacters: ['.', ' ', '$', ...QUOTES], quotes: QUOTES, read: readMongo, build: buildMongoSuggestions });
}

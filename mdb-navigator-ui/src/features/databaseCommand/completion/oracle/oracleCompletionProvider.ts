// Completion for Oracle tabs. As sqliteCompletionProvider.ts: oracleContext.ts reads the text, oracleSuggestions.ts makes the list, and
// completionProvider.ts hands it to the editor.
import { registerCompletion } from '../completionProvider';
import { readOracle } from './oracleContext';
import { buildOracleSuggestions } from './oracleSuggestions';

export function registerOracleCompletion(): void {
  registerCompletion({ language: 'oracle', triggerCharacters: ['.', ' ', '"', '%'], quotes: ['"'], read: readOracle, build: buildOracleSuggestions });
}

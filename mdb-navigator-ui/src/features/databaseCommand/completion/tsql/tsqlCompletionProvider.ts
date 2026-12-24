// Completion for SQL Server tabs, whose editor language is Monaco's own `sql`: tsqlContext.ts reads the text, tsqlSuggestions.ts makes the
// list, and completionProvider.ts hands it to the editor.
import { registerCompletion } from '../completionProvider';
import { readTsql } from './tsqlContext';
import { buildTsqlSuggestions } from './tsqlSuggestions';

export function registerTsqlCompletion(): void {
  registerCompletion({ language: 'sql', triggerCharacters: ['.', ' ', '[', '@', '#'], read: readTsql, build: buildTsqlSuggestions });
}

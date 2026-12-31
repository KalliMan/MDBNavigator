// Makes @monaco-editor/react use the bundled Monaco instead of downloading another copy from a CDN.
// The pgsql language (highlighting, completion) from monaco-sql-languages registers into
// this bundled instance; with the CDN copy the editor fell back to Monaco's basic pgsql mode, which
// only highlights reserved words (TABLE yes, DROP/VIEW no). It also removes the runtime CDN dependency.
import { loader } from '@monaco-editor/react';
// Editor core and features without Monaco's own basic languages (their 'pgsql' would compete).
import * as monaco from 'monaco-editor/esm/vs/editor/edcore.main';
import EditorWorker from 'monaco-editor/esm/vs/editor/editor.worker?worker';
import PgSQLWorker from 'monaco-sql-languages/esm/languages/pgsql/pgsql.worker?worker';
import MySQLWorker from 'monaco-sql-languages/esm/languages/mysql/mysql.worker?worker';
import 'monaco-sql-languages/esm/languages/pgsql/pgsql.contribution';
import 'monaco-sql-languages/esm/languages/mysql/mysql.contribution';
// Monaco's basic SQL language, for SQL Server tabs (sqlDialect.ts): its keywords are T-SQL's. The editor core above has
// no basic languages, so this one is imported by itself; its tokenizer loads when a tab first uses it. Highlighting and
// comment toggling only: no worker and no checks. Its completion is ours (tsqlCompletionProvider.ts). The .js ending is needed
// for TypeScript to find its typings.
import 'monaco-editor/esm/vs/basic-languages/sql/sql.contribution.js';
import { LanguageIdEnum, loadLanguage, setupLanguageFeatures } from 'monaco-sql-languages';
import { completionService } from '../completion/completionService';
import { registerMongoCompletion } from '../completion/mongodb/mongoCompletionProvider';
import { mysqlCompletionService } from '../completion/mysql/mysqlCompletionService';
import { parserText } from '../completion/mysql/mysqlText';
import { registerSqliteCompletion } from '../completion/sqlite/sqliteCompletionProvider';
import { registerTsqlCompletion } from '../completion/tsql/tsqlCompletionProvider';
import { textToColour, type ColouredPart } from './highlightedLines';
// Monaco's own adapter for the old worker options (moduleId, label, createData); its JSON language uses it.
import { createWebWorker as createLegacyWebWorker } from 'monaco-editor/esm/vs/common/workers.js';

self.MonacoEnvironment = {
  // monaco-sql-languages requests its worker with the language id as label.
  getWorker(_workerId: string, label: string) {
    if (label === 'pgsql') return new PgSQLWorker();
    if (label === 'mysql') return new MySQLWorker();
    return new EditorWorker();
  },
};

// monaco-sql-languages (up to 1.3.1) still calls editor.createWebWorker with the old options. Since Monaco 0.53
// that function wants a ready `worker` instead; without one it silently fell back to a plain editor worker on the
// main thread, so validation and completion failed ("Missing requestHandler or method: doValidation" /
// "doCompletionWithEntities") and the pgsql worker never started. Calls without `worker` go through Monaco's
// adapter, which creates the worker via MonacoEnvironment.getWorker and sends createData the way the pgsql worker
// expects; calls that already pass a worker (the adapter's own) go straight through.
const createWebWorker = monaco.editor.createWebWorker;
monaco.editor.createWebWorker = ((opts: Parameters<typeof createWebWorker>[0] | LegacyWebWorkerOptions) =>
  'worker' in opts ? createWebWorker(opts) : createLegacyWebWorker(opts)) as typeof createWebWorker;

// Our own editor themes, so the editor's background matches the app's (--canvas in src/index.css).
export const MONACO_THEMES = { light: 'mdbnavigator-light', dark: 'mdbnavigator-dark' } as const;

monaco.editor.defineTheme(MONACO_THEMES.light, {
  base: 'vs',
  inherit: true,
  // The default number colour is 4.33:1 on the current-line colour below; this one is 5.05:1. Light theme only.
  rules: [
    { token: 'number', foreground: '0a7a4f' },
    // T-SQL's texts and operators are 4.00:1 and 3.64:1 on white.
    { token: 'string.sql', foreground: 'c00000' },
    { token: 'operator.sql', foreground: '5b6b7c' },
    // MongoDB's commands: the methods, operators and types in the colours that VS Code gives JavaScript. Monaco's themes have none for them.
    { token: 'predefined.mongodb', foreground: '795e26' },
    { token: 'operator.mongodb', foreground: 'af00db' },
    { token: 'type.mongodb', foreground: '1f6f86' },
  ],
  colors: {
    'editor.background': '#ffffff',
    'editorGutter.background': '#ffffff',
    'editorLineNumber.foreground': '#8b929c',
    'editorLineNumber.activeForeground': '#1f2328',
    'editor.lineHighlightBackground': '#f5f8ff',
    'editor.lineHighlightBorder': '#00000000',
  },
});

monaco.editor.defineTheme(MONACO_THEMES.dark, {
  base: 'vs-dark',
  inherit: true,
  rules: [
    // Monaco's own are 4.16:1 and 4.12:1 on the background.
    { token: 'comment', foreground: '6a9955' },
    { token: 'string.sql', foreground: 'ff6b6b' },
    { token: 'predefined.mongodb', foreground: 'dcdcaa' },
    { token: 'operator.mongodb', foreground: 'c586c0' },
    { token: 'type.mongodb', foreground: '4ec9b0' },
    // Monaco's own is 3.71:1 on the current-line colour.
    { token: 'regexp.mongodb', foreground: 'd98ca8' },
  ],
  colors: {
    'editor.background': '#1e1f22',
    'editorGutter.background': '#1e1f22',
    'editorLineNumber.foreground': '#6f737a',
    'editorLineNumber.activeForeground': '#dfe1e5',
    'editor.lineHighlightBackground': '#26282b',
    'editor.lineHighlightBorder': '#00000000',
  },
});

// The pgsql contribution above already set the language's features up with the library's keyword-only completion.
// Setting them up again replaces that registration (it disposes the old providers first, so no keyword is listed
// twice) with ours, which adds the connected database's names; the other features are repeated as they were.
// No diagnostics: the library's parser (dt-sql-parser 4.3) marks valid PostgreSQL as wrong, e.g. the "as" in
// `sum(p.amount) as revenue` or `round(avg(x), 2) as a`, and a red line under correct SQL looks like a bug in the
// app. PostgreSQL's own error is marked at its exact place after a run (errorLocation.ts), which is never wrong.
setupLanguageFeatures(LanguageIdEnum.PG, {
  completionItems: { enable: true, completionService, triggerCharacters: ['.', ' '] },
  diagnostics: false,
  references: true,
  definitions: true,
});

// MySQL and MariaDB, as PostgreSQL above: the library's parser runs in its worker (2.3 MB, loaded when a MySQL tab first asks for
// a list) and reads the text as parserText gives it (DELIMITER, a backtick still being typed); mysqlCompletionService.ts makes the
// list. No error marks, as for PostgreSQL. A typed backtick opens the list too.
setupLanguageFeatures(LanguageIdEnum.MYSQL, {
  completionItems: { enable: true, completionService: mysqlCompletionService, triggerCharacters: ['.', ' ', '`'] },
  diagnostics: false,
  references: true,
  definitions: true,
  preprocessCode: parserText,
});

// A typed backtick is closed at once, as quotes are, so the parser sees a whole name while it is being typed. The library sets the
// language's configuration when a tab first uses it, once the language is loaded; this waits for the same load and comes after it,
// and the configuration set last counts.
monaco.languages.onLanguage(LanguageIdEnum.MYSQL, () => {
  void loadLanguage(LanguageIdEnum.MYSQL)
    .then(() => import('./mysqlLanguage'))
    .then(({ mysqlConfiguration }) => monaco.languages.setLanguageConfiguration(LanguageIdEnum.MYSQL, mysqlConfiguration));
});

// The last registration wins, so this replaces the library's own colours for this language.
monaco.languages.registerTokensProviderFactory('mysql', {
  create: async () => (await import('./mysqlLanguage')).mysqlLanguage,
});

// SQLite: a language of our own (sqliteLanguage.ts), loaded when a tab first uses it, for colours, comment toggling and closing
// quotes. Its completion is ours too (sqliteCompletionProvider.ts).
monaco.languages.register({ id: 'sqlite', aliases: ['SQLite'] });
monaco.languages.registerTokensProviderFactory('sqlite', {
  create: async () => (await import('./sqliteLanguage')).sqliteLanguage,
});
monaco.languages.onLanguage('sqlite', () => {
  void import('./sqliteLanguage').then(({ sqliteConfiguration }) => monaco.languages.setLanguageConfiguration('sqlite', sqliteConfiguration));
});

// Oracle: a language of our own too (oracleLanguage.ts), for the same things.
monaco.languages.register({ id: 'oracle', aliases: ['Oracle'] });
monaco.languages.registerTokensProviderFactory('oracle', {
  create: async () => (await import('./oracleLanguage')).oracleLanguage,
});
monaco.languages.onLanguage('oracle', () => {
  void import('./oracleLanguage').then(({ oracleConfiguration }) => monaco.languages.setLanguageConfiguration('oracle', oracleConfiguration));
});
// Offers nothing until 2.21f brings the completion. exclusive: without it Monaco lists every word of the open tabs, and Enter inserts one.
monaco.languages.registerCompletionItemProvider({ language: 'oracle', exclusive: true }, { provideCompletionItems: () => ({ suggestions: [] }) });

// MongoDB: a language of our own too (mongoLanguage.ts), for the same things. Its completion is ours as
// well (mongoCompletionProvider.ts).
monaco.languages.register({ id: 'mongodb', aliases: ['MongoDB'] });
monaco.languages.registerTokensProviderFactory('mongodb', {
  create: async () => (await import('./mongoLanguage')).mongoLanguage,
});
monaco.languages.onLanguage('mongodb', () => {
  void import('./mongoLanguage').then(({ mongoConfiguration }) => monaco.languages.setLanguageConfiguration('mongodb', mongoConfiguration));
});

registerTsqlCompletion();
registerSqliteCompletion();
registerMongoCompletion();

loader.config({ monaco });

// The colours of a text as the editor would show it, line by line (HighlightedCode.tsx). Monaco answers with HTML; only its classes and
// lengths are read, so no text of a database or an AI service gets into the page as HTML.
export async function colourParts(text: string, language: string, theme: 'light' | 'dark'): Promise<ColouredPart[][]> {
  // The library loads a language when a tab first uses it, and Monaco would wait for that here, for ever without such a tab.
  if (([LanguageIdEnum.PG, LanguageIdEnum.MYSQL] as string[]).includes(language)) {
    await loadLanguage(language);
  }
  // Without an open editor Monaco still has its own theme.
  monaco.editor.setTheme(MONACO_THEMES[theme]);
  const html = await monaco.editor.colorize(textToColour(text), language, {});
  const lines = new DOMParser().parseFromString(html, 'text/html').body.querySelectorAll(':scope > span');
  return Array.from(lines, line => Array.from(line.children, part => ({ className: part.className, length: part.textContent?.length ?? 0 })));
}

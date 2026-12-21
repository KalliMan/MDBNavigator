import { conf, language } from 'monaco-sql-languages/esm/languages/mysql/mysql';
import type { languages } from 'monaco-editor';

// The library's MySQL colours with four corrections, because its rules lose their way in ordinary scripts:
// - 'it\'s' ended at the quote after the backslash, and everything behind it was coloured as text.
// - 5--1 began a comment; MySQL wants a blank after the two dashes.
// - An executable comment (/*!40101 SET ... */, /*M! ... */ on MariaDB) is SQL that runs, so only its marks are grey.
// - A DELIMITER line is a command.
const library = language as languages.IMonarchLanguage;

const quotedText = (quote: string): languages.IMonarchLanguageRule[] => [
  [new RegExp(`[^\\\\${quote}]+`), 'string.escape'],
  [/\\./, 'string.escape'],
  [/\\$/, 'string.escape'],
  [new RegExp(quote + quote), 'string'],
  [new RegExp(quote), { token: 'string', next: '@pop' }],
];

export const mysqlLanguage: languages.IMonarchLanguage = {
  ...library,
  tokenizer: {
    ...library.tokenizer,
    root: [
      [/^\s*delimiter(?:\s.*)?$/, 'keyword'],
      [/\/\*m?!\d*/, { token: 'comment.quote', next: '@executable' }],
      ...library.tokenizer.root,
    ],
    // Inside an executable comment: the root's rules, and its closing mark. Only here: a */ in the root is an operator and a slash (2*/*c*/3 has a comment in it).
    executable: [
      [/\*\//, { token: 'comment.quote', next: '@pop' }],
      { include: 'root' },
    ],
    comments: [
      [/--(?=\s|$).*/, 'comment'],
      [/#.*/, 'comment'],
      [/\/\*/, { token: 'comment.quote', next: '@comment' }],
    ],
    stringSingle: quotedText("'"),
    stringDouble: quotedText('"'),
  },
};

// The library's configuration, with the backtick closed and put around a selection as quotes are (monacoSetup.ts).
const libraryConfiguration = conf as languages.LanguageConfiguration;

export const mysqlConfiguration: languages.LanguageConfiguration = {
  ...libraryConfiguration,
  autoClosingPairs: [...(libraryConfiguration.autoClosingPairs ?? []), { open: '`', close: '`', notIn: ['string', 'comment'] }],
  surroundingPairs: [...(libraryConfiguration.surroundingPairs ?? []), { open: '`', close: '`' }],
};

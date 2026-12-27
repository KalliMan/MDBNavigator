import type { languages } from 'monaco-editor';
import { SQLITE_FUNCTIONS, SQLITE_KEYWORDS, SQLITE_TYPES } from '../completion/sqlite/sqliteWords';

// SQLite's colours. Neither Monaco nor monaco-sql-languages has a SQLite language, and PostgreSQL's reads [name], `name`, x'00' and the
// parameters differently and doesn't know GLOB, PRAGMA or AUTOINCREMENT. The kinds of token are those of the other languages here, so the
// themes give them the same colours.

// From one quote to the next, over line breaks too. The quote written twice stands for itself; a backslash has no meaning.
const quoted = (quote: string, mark: string, inside: string): languages.IMonarchLanguageRule[] => [
  [new RegExp(`[^${quote}]+`), inside],
  [new RegExp(quote + quote), mark],
  [new RegExp(quote), { token: mark, next: '@pop' }],
];

export const sqliteLanguage: languages.IMonarchLanguage = {
  defaultToken: '',
  tokenPostfix: '.sql',
  ignoreCase: true,
  brackets: [{ open: '(', close: ')', token: 'delimiter.paren' }],
  keywords: SQLITE_KEYWORDS,
  types: SQLITE_TYPES,
  functions: SQLITE_FUNCTIONS,
  // Everything beyond ASCII may stand in a name.
  name: /(?:[a-z_]|[^ -~\s])(?:[\w$]|[^ -~\s])*/,
  digits: /\d(?:_?\d)*/,
  tokenizer: {
    root: [
      // No blank is needed after the two dashes: 5--1 is 5.
      [/--.*/, 'comment'],
      [/\/\*/, { token: 'comment.quote', next: '@comment' }],
      [/\s+/, 'white'],
      [/x'[^']*(?:'|$)/, 'string'],
      [/'/, { token: 'string', next: '@text' }],
      [/"/, { token: 'identifier.quote', next: '@doubleQuoted' }],
      [/`/, { token: 'identifier.quote', next: '@backquoted' }],
      [/\[/, { token: 'identifier.quote', next: '@bracketed' }],
      [/0x[\da-f](?:_?[\da-f])*/, 'number'],
      [/(?:@digits(?:\.(?:@digits)?)?|\.@digits)(?:e[+-]?@digits)?/, 'number'],
      [/\?\d*|[:@$]@name/, 'variable'],
      // A function's name is one only in front of a bracket: "count", "rank" and "total" are columns too.
      [/@name(?=\s*\()/, { cases: { '@functions': 'predefined', '@types': 'type', '@keywords': 'keyword', '@default': 'identifier' } }],
      [/@name/, { cases: { '@types': 'type', '@keywords': 'keyword', '@default': 'identifier' } }],
      [/[()]/, '@brackets'],
      [/[;,.]/, 'delimiter'],
      [/[<>=!%&+\-*/|~]/, 'operator.symbol'],
    ],
    // Not nested, as in SQLite.
    comment: [
      [/[^*/]+/, 'comment'],
      [/\*\//, { token: 'comment.quote', next: '@pop' }],
      [/./, 'comment'],
    ],
    text: quoted("'", 'string', 'string.escape'),
    doubleQuoted: quoted('"', 'identifier.quote', 'identifier.quote'),
    backquoted: quoted('`', 'identifier.quote', 'identifier.quote'),
    // Ends at the first closing bracket: there is no way to write one inside.
    bracketed: [
      [/[^\]]+/, 'identifier.quote'],
      [/\]/, { token: 'identifier.quote', next: '@pop' }],
    ],
  },
};

const quotes = ["'", '"', '`'].map(quote => ({ open: quote, close: quote }));
const brackets = [{ open: '(', close: ')' }, { open: '[', close: ']' }];

export const sqliteConfiguration: languages.LanguageConfiguration = {
  comments: { lineComment: '--', blockComment: ['/*', '*/'] },
  // Without [ ]: those are quotes here, and a bracket inside them has no partner.
  brackets: [['(', ')']],
  autoClosingPairs: [...brackets, ...quotes.map(pair => ({ ...pair, notIn: ['string', 'comment'] }))],
  surroundingPairs: [...brackets, ...quotes],
};

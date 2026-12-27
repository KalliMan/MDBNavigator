import type { languages } from 'monaco-editor';
import {
  MONGO_ACCUMULATORS, MONGO_AGGREGATE_METHODS, MONGO_COLLECTION_METHODS, MONGO_CONSTRUCTORS, MONGO_DATABASE_METHODS, MONGO_EXPRESSIONS,
  MONGO_FIELD_CONDITIONS, MONGO_FILTER_CONDITIONS, MONGO_FIND_METHODS, MONGO_JSON_KEYS, MONGO_PARTS, MONGO_STAGES, MONGO_UPDATES,
  MONGO_WINDOW_FUNCTIONS,
} from '../completion/mongodb/mongoWords';

// The colours of MongoDB's commands: db.films.find({ year: { $gt: 2000 } }). Not Monaco's JavaScript: that would colour "function", "const" and
// the rest, which aren't read here, and would know neither the methods nor the operators. Where a text, a comment or a regular expression
// ends is as in the server's MongoLexer.
// Only known names have a colour, and an operator only in front of a colon, so a typing mistake shows before the command runs.

// From one quote to the next in the same line. A backslash at the line's end goes on with the text in the next line.
const quoted = (quote: string): languages.IMonarchLanguageRule[] => [
  [new RegExp(`[^\\\\${quote}]+$`), 'string', '@pop'],
  [new RegExp(`[^\\\\${quote}]+`), 'string'],
  [/\\$/, 'string.escape'],
  [/\\.$/, 'string.escape', '@pop'],
  [/\\./, 'string.escape'],
  [new RegExp(quote), 'string', '@pop'],
];

export const mongoLanguage: languages.IMonarchLanguage = {
  defaultToken: '',
  tokenPostfix: '.mongodb',
  brackets: [
    { open: '{', close: '}', token: 'delimiter.curly' },
    { open: '[', close: ']', token: 'delimiter.square' },
    { open: '(', close: ')', token: 'delimiter.parenthesis' },
  ],
  constants: ['true', 'false', 'null', 'new'],
  numbers: ['Infinity', 'NaN'],
  methods: [...MONGO_DATABASE_METHODS, ...MONGO_COLLECTION_METHODS, ...MONGO_FIND_METHODS, ...MONGO_AGGREGATE_METHODS],
  constructors: MONGO_CONSTRUCTORS,
  values: MONGO_JSON_KEYS,
  operators: [
    ...MONGO_STAGES, ...MONGO_FIELD_CONDITIONS, ...MONGO_FILTER_CONDITIONS, ...MONGO_UPDATES, ...MONGO_ACCUMULATORS, ...MONGO_WINDOW_FUNCTIONS,
    ...MONGO_EXPRESSIONS, ...MONGO_PARTS,
  ],
  // Everything beyond ASCII may stand in a name.
  name: /(?:[a-zA-Z_$]|[^ -~\s])(?:[\w$]|[^ -~\s])*/,
  tokenizer: {
    root: [
      [/\/\/.*/, 'comment'],
      [/\/\*/, 'comment', '@comment'],
      [/\s+/, 'white'],
      // The name of a field, or an operator in its place. With quotes too: that is how results are copied.
      [/@name(?=\s*:)/, { cases: { '@operators': 'operator', '@values': 'type', '@default': 'identifier' } }],
      [/(["'])(\$\w+)(["'])(?=\s*:)/, ['string', { cases: { '@operators': 'operator', '@values': 'type', '@default': 'string' } }, 'string']],
      // A collection can be called db too: db.db.find().
      [/\.\s*db(?![\w$])/, 'identifier'],
      [/db(?=\s*(?:[.[]|$))/, 'keyword'],
      [/@name(?=\s*\()/, { cases: { '@methods': 'predefined', '@constructors': 'type', '@default': 'identifier' } }],
      // These two are values without brackets too.
      [/(?:MinKey|MaxKey)(?![\w$])/, 'type'],
      [/@name/, { cases: { '@constants': 'keyword', '@numbers': 'number', '@default': 'identifier' } }],
      [/(?:0[xXoObB][\da-fA-F_]+|(?:\d[\d_]*(?:\.[\d_]*)?|\.\d[\d_]*)(?:[eE][+-]?\d+)?n?)(?![\w$.])/, 'number'],
      [/\d[\w$.]*/, 'identifier'],
      // Alone at the line's end: a text that isn't there yet.
      [/["']$/, 'string'],
      [/"/, 'string', '@doubleQuoted'],
      [/'/, 'string', '@singleQuoted'],
      [/`/, 'string', '@template'],
      // A slash is never a division: nothing is calculated here. One inside [ ] doesn't end the expression.
      [/\/(?:[^\\/[]|\\.|\[(?:[^\]\\]|\\.)*\])+\/[\w$]*/, 'regexp'],
      [/\/.*/, 'regexp'],
      [/[{}[\]()]/, '@brackets'],
      [/[;,.:]/, 'delimiter'],
    ],
    comment: [
      [/[^*]+/, 'comment'],
      [/\*\//, 'comment', '@pop'],
      [/\*/, 'comment'],
    ],
    doubleQuoted: quoted('"'),
    singleQuoted: quoted("'"),
    // Refused by the server, but it is a text all the same.
    template: [
      [/[^\\`]+/, 'string'],
      [/\\.?/, 'string.escape'],
      [/`/, 'string', '@pop'],
    ],
  },
};

const quotes = ['"', "'"].map(quote => ({ open: quote, close: quote }));
const brackets = [{ open: '{', close: '}' }, { open: '[', close: ']' }, { open: '(', close: ')' }];

export const mongoConfiguration: languages.LanguageConfiguration = {
  comments: { lineComment: '//', blockComment: ['/*', '*/'] },
  brackets: brackets.map(({ open, close }) => [open, close]),
  autoClosingPairs: [...brackets, ...quotes].map(pair => ({ ...pair, notIn: ['string', 'comment'] })),
  surroundingPairs: [...brackets, ...quotes],
  // A $ belongs to the word: $match is one.
  wordPattern: /-?\d*\.\d\w*|[^\s`~!@#%^&*()\-=+[{\]}\\|;:'",.<>/?]+/,
};

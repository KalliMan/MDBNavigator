import type { languages } from 'monaco-editor';
import { ORACLE_FUNCTIONS, ORACLE_KEYWORDS, ORACLE_TYPES } from '../completion/oracle/oracleWords';

// Oracle's colours, for SQL, PL/SQL and the lines of SQL*Plus that the app understands (OracleScriptSplitter.cs). Neither Monaco nor
// monaco-sql-languages has an Oracle language. The kinds of token are those of the other languages here, so the themes give them the same
// colours.
export const oracleLanguage: languages.IMonarchLanguage = {
  defaultToken: '',
  tokenPostfix: '.sql',
  ignoreCase: true,
  brackets: [{ open: '(', close: ')', token: 'delimiter.paren' }],
  keywords: ORACLE_KEYWORDS,
  types: ORACLE_TYPES,
  functions: ORACLE_FUNCTIONS,
  // Everything beyond ASCII may stand in a name.
  name: /(?:[a-z]|[^ -~\s])(?:[\w$#]|[^ -~\s])*/,
  tokenizer: {
    // Where a statement begins, or one inside a block.
    root: [
      // Only here are they SQL*Plus' own lines. In a block, rem can be a variable: rem := 1.
      [/^\s*rem(?:ark)?(?!\s*:=)(?:\s.*)?$/, 'comment'],
      [/^(\s*)(pro(?:mpt)?)(?!\s*:=)(\s.*|)$/, ['white', 'keyword', 'string']],
      // These end with their line, without a semicolon. SET TRANSACTION and the like are the server's.
      [/^(\s*)(exec(?:ute)?|set(?!\s+(?:transaction|role|constraints?)\b)|show?)(?![\w$#])/, ['white', { token: 'keyword', next: '@line' }]],
      [/^\s*\/\s*$/, 'delimiter'],
      { include: '@space' },
      [/(?=\S)/, { token: '', next: '@statement' }],
    ],
    statement: [
      // A line with only a slash ends a statement.
      [/^\s*\/\s*$/, { token: 'delimiter', next: '@pop' }],
      { include: '@space' },
      [/;/, { token: 'delimiter', next: '@pop' }],
      // q'[it's]': up to the bracket's partner, or the same character again, with a quote right behind it.
      [/n?q'\[/, { token: 'string', next: '@quoted.]' }],
      [/n?q'\(/, { token: 'string', next: '@quoted.)' }],
      [/n?q'\{/, { token: 'string', next: '@quoted.}' }],
      [/n?q'</, { token: 'string', next: '@quoted.>' }],
      [/n?q'\./, { token: 'string', next: '@quotedByDots' }],
      [/n?q'(\S)/, { token: 'string', next: '@quoted.$1' }],
      [/n?'/, { token: 'string', next: '@text' }],
      [/"[^"]*(?:"|$)/, 'identifier.quote'],
      // 1..10 is a range, not the number 1. and another.
      [/(?:\d+(?:\.(?!\.)\d*)?|\.\d+)(?:e[+-]?\d+)?(?:[fd](?![\w$#]))?/, 'number'],
      // :new and :old in a trigger, and a placeholder.
      [/:(?:@name|\d+)/, 'variable'],
      [/%(?:bulk_exceptions|bulk_rowcount|found|isopen|notfound|rowcount|rowtype|type)(?![\w$#])/, 'keyword'],
      [/\.\./, 'delimiter'],
      // Behind a dot stands a name, whatever it is: t.comment, list.count.
      [/(\.)(\s*)(@name)/, ['delimiter', 'white', 'identifier']],
      // A function's name is one only in front of a bracket: "count" and "rank" are columns too.
      [/@name(?=\s*\()/, { cases: { '@functions': 'predefined', '@types': 'type', '@keywords': 'keyword', '@default': 'identifier' } }],
      [/@name/, { cases: { '@types': 'type', '@keywords': 'keyword', '@default': 'identifier' } }],
      [/[()]/, '@brackets'],
      [/[,.]/, 'delimiter'],
      [/[<>=!^%&+\-*/|:@]/, 'operator.symbol'],
    ],
    line: [
      [/^/, { token: '', next: '@pop' }],
      // A text that isn't closed ends with its line, as the statement does: set sqlprompt it's
      [/n?'(?:[^']|'')*$/, 'string'],
      { include: '@statement' },
    ],
    space: [
      // Hints, in the colour of the functions: they are no comments, the server follows them.
      [/--\+.*/, 'predefined'],
      [/\/\*\+/, { token: 'predefined', next: '@hint' }],
      [/--.*/, 'comment'],
      [/\/\*/, { token: 'comment.quote', next: '@comment' }],
      [/\s+/, 'white'],
    ],
    // Neither is nested.
    comment: [
      [/[^*]+/, 'comment'],
      [/\*\//, { token: 'comment.quote', next: '@pop' }],
      [/\*/, 'comment'],
    ],
    hint: [
      [/[^*]+/, 'predefined'],
      [/\*\//, { token: 'predefined', next: '@pop' }],
      [/\*/, 'predefined'],
    ],
    // Over line breaks too. The quote written twice stands for itself; a backslash has no meaning.
    text: [
      [/[^']+/, 'string'],
      [/''/, 'string.escape'],
      [/'/, { token: 'string', next: '@pop' }],
    ],
    // $S2 is what stands behind the dot in the state's name: the character that ends the text.
    quoted: [
      [/$S2'/, { token: 'string', next: '@pop' }],
      [/./, 'string'],
    ],
    quotedByDots: [
      [/\.'/, { token: 'string', next: '@pop' }],
      [/./, 'string'],
    ],
  },
};

const quotes = ["'", '"'].map(quote => ({ open: quote, close: quote }));
const brackets = [{ open: '(', close: ')' }];

export const oracleConfiguration: languages.LanguageConfiguration = {
  comments: { lineComment: '--', blockComment: ['/*', '*/'] },
  brackets: [['(', ')']],
  autoClosingPairs: [...brackets, ...quotes.map(pair => ({ ...pair, notIn: ['string', 'comment'] }))],
  surroundingPairs: [...brackets, ...quotes],
  // With # and $, so that a double click takes the whole of SERIAL#.
  wordPattern: /(?:[a-z]|[^ -~\s])(?:[\w$#]|[^ -~\s])*|\d+(?:\.\d+)?/i,
};

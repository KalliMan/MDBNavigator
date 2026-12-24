import type { languages } from 'monaco-editor';

// SQLite's colours. Neither Monaco nor monaco-sql-languages has a SQLite language, and PostgreSQL's reads [name], `name`, x'00' and the
// parameters differently and doesn't know GLOB, PRAGMA or AUTOINCREMENT. The kinds of token are those of the other languages here, so the
// themes give them the same colours.

// All of sqlite3_keyword_name (147 in SQLite 3.54), and TRUE and FALSE, which SQLite reads as 1 and 0.
const keywords = `
ABORT ACTION ADD AFTER ALL ALTER ALWAYS ANALYZE AND AS ASC ATTACH AUTOINCREMENT BEFORE BEGIN BETWEEN BY CASCADE CASE CAST CHECK COLLATE
COLUMN COMMIT CONFLICT CONSTRAINT CREATE CROSS CURRENT CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP DATABASE DEFAULT DEFERRABLE DEFERRED
DELETE DESC DETACH DISTINCT DO DROP EACH ELSE END ESCAPE EXCEPT EXCLUDE EXCLUSIVE EXISTS EXPLAIN FAIL FALSE FILTER FIRST FOLLOWING FOR
FOREIGN FROM FULL GENERATED GLOB GROUP GROUPS HAVING IF IGNORE IMMEDIATE IN INDEX INDEXED INITIALLY INNER INSERT INSTEAD INTERSECT INTO IS
ISNULL JOIN KEY LAST LEFT LIKE LIMIT MATCH MATERIALIZED NATURAL NO NOT NOTHING NOTNULL NULL NULLS OF OFFSET ON OR ORDER OTHERS OUTER OVER
PARTITION PLAN PRAGMA PRECEDING PRIMARY QUERY RAISE RANGE RECURSIVE REFERENCES REGEXP REINDEX RELEASE RENAME REPLACE RESTRICT RETURNING
RIGHT ROLLBACK ROW ROWS SAVEPOINT SELECT SET TABLE TEMP TEMPORARY THEN TIES TO TRANSACTION TRIGGER TRUE UNBOUNDED UNION UNIQUE UPDATE USING
VACUUM VALUES VIEW VIRTUAL WHEN WHERE WINDOW WITH WITHOUT`.trim().split(/\s+/);

// A column can be declared with any words. These are SQLite's own and the usual ones of other databases, without DATE, which is more often a
// column's name.
const types = `
ANY BIGINT BLOB BOOLEAN CHAR DATETIME DECIMAL DOUBLE FLOAT INT INTEGER NUMERIC NVARCHAR REAL SMALLINT TEXT TIMESTAMP TINYINT VARCHAR
`.trim().split(/\s+/);

// "select distinct name from pragma_function_list", without the operators (LIKE, GLOB, MATCH, ->) and the ones for SQLite's own use.
const functions = `
ABS ACOS ACOSH ASIN ASINH ATAN ATAN2 ATANH AVG BM25 CEIL CEILING CHANGES CHAR COALESCE CONCAT CONCAT_WS COS COSH COUNT CUME_DIST DATE DATETIME
DEGREES DENSE_RANK EXP FIRST_VALUE FLOOR FORMAT GROUP_CONCAT HEX HIGHLIGHT IF IFNULL IIF INSTR JSON JSON_ARRAY JSON_ARRAY_INSERT
JSON_ARRAY_LENGTH JSON_ERROR_POSITION JSON_EXTRACT JSON_GROUP_ARRAY JSON_GROUP_OBJECT JSON_INSERT JSON_OBJECT JSON_PATCH JSON_PRETTY JSON_QUOTE
JSON_REMOVE JSON_REPLACE JSON_SET JSON_TYPE JSON_VALID JSONB JSONB_ARRAY JSONB_ARRAY_INSERT JSONB_EXTRACT JSONB_GROUP_ARRAY JSONB_GROUP_OBJECT
JSONB_INSERT JSONB_OBJECT JSONB_PATCH JSONB_REMOVE JSONB_REPLACE JSONB_SET JULIANDAY LAG LAST_INSERT_ROWID LAST_VALUE LEAD LENGTH LIKELIHOOD
LIKELY LN LOG LOG10 LOG2 LOWER LTRIM MAX MIN MOD NTH_VALUE NTILE NULLIF OCTET_LENGTH PERCENT_RANK PI POW POWER PRINTF QUOTE RADIANS RANDOM
RANDOMBLOB RANK REPLACE ROUND ROW_NUMBER RTRIM SIGN SIN SINH SNIPPET SQLITE_VERSION SQRT STRFTIME STRING_AGG SUBSTR SUBSTRING SUM TAN TANH TIME
TIMEDIFF TOTAL TOTAL_CHANGES TRIM TRUNC TYPEOF UNHEX UNICODE UNISTR UNISTR_QUOTE UNIXEPOCH UNLIKELY UPPER ZEROBLOB`.trim().split(/\s+/);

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
  keywords,
  types,
  functions,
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

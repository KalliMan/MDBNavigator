// The words of a SQLite text: what sqliteContext.ts reads instead of a syntax tree. As tsqlTokens.ts, by SQLite's rules: comments don't nest,
// "name", `name` and [name], and no N'text'.
import { matchAt, token, tokenize as tokenizeBy, type Token, type TokenRules, type Tokens } from '../tokens';

// parameter: ?1, :name, @name or $name
export type SqliteToken = Token<'parameter'>;
export type SqliteTokens = Tokens<'parameter'>;

export type SqliteQuote = '"' | '`' | '[';
export const closingQuote = (quote: SqliteQuote) => quote === '[' ? ']' : quote;

// A quoted name ends at the end of its line at the latest: names with a line break are rarer than names still being typed.
const QUOTED: Record<SqliteQuote, RegExp> = {
  '"': /"((?:[^"\r\n]|"")*)("?)/y,
  '`': /`((?:[^`\r\n]|``)*)(`?)/y,
  // Ends at the first closing bracket: there is no way to write one inside.
  '[': /\[([^\]\r\n]*)(\]?)/y,
};
const WORD = /(?:[A-Za-z_]|\P{ASCII})(?:[\w$]|\P{ASCII})*/uy;
const PARAMETER = /\?\d*|[:@$](?:[\w$]|\P{ASCII})+/uy;
const NUMBER = /(?:\d|\.\d)[\w.]*/y;

const isQuote = (character: string): character is SqliteQuote => character in QUOTED;

// A quoted name, a number, a word, a parameter or a symbol.
function add(tokens: SqliteToken[], text: string, start: number): number {
  const character = text[start];
  const name = isQuote(character) ? matchAt(QUOTED[character], text, start) : null;
  if (name && isQuote(character)) {
    const end = start + name[0].length;
    const quote = closingQuote(character);
    tokens.push(token('name', quote === ']' ? name[1] : name[1].split(quote + quote).join(quote), start, end, name[2] === ''));
    return end;
  }
  const number = matchAt(NUMBER, text, start);
  const word = number ? null : matchAt(WORD, text, start);
  const parameter = number || word ? null : matchAt(PARAMETER, text, start);
  const end = start + ((number ?? word ?? parameter)?.[0].length ?? 1);
  tokens.push(token(number ? 'number' : word ? 'word' : parameter ? 'parameter' : 'symbol', text.slice(start, end), start, end));
  return end;
}

const RULES: TokenRules<'parameter'> = {
  // SQLite's blanks. Every other character beyond ASCII, a no-break space too, belongs to a name.
  space: /[ \t\r\n\f]+/y,
  lineComment: /--[^\n]*/y,
  // Without the closing quote; a quote inside the string is doubled. x'00' is a blob.
  string: /[Xx]?'[^']*(?:''[^']*)*/y,
  commentEnd: (text, position) => {
    const end = text.indexOf('*/', position + 2);
    return end < 0 ? -1 : end + 2;
  },
  add,
};

export const tokenize = (text: string, from = 0): SqliteTokens => tokenizeBy(text, from, RULES);

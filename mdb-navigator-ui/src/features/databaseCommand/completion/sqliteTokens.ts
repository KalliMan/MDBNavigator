// The words of a SQLite text: what sqliteContext.ts reads instead of a syntax tree. As tsqlTokens.ts, by SQLite's rules: comments don't nest,
// "name", `name` and [name], and no N'text'.
export interface SqliteToken {
  // parameter: ?1, :name, @name or $name
  kind: 'word' | 'name' | 'string' | 'number' | 'parameter' | 'symbol';
  // A quoted name without its quotes, anything else as written.
  text: string;
  // An unquoted word in upper case, to compare with keywords; '' for every other kind.
  word: string;
  // A symbol's character, such as ( or . ; '' for every other kind. Not text: a quoted name may be "(".
  symbol: string;
  start: number;
  end: number;
  // A quoted name that isn't closed before the line or the text ends.
  isOpen: boolean;
}

export interface SqliteTokens {
  tokens: SqliteToken[];
  // The text ends inside a comment or a string.
  endsInside: boolean;
}

export type SqliteQuote = '"' | '`' | '[';
export const closingQuote = (quote: SqliteQuote) => quote === '[' ? ']' : quote;

// SQLite's blanks. Every other character beyond ASCII, a no-break space too, belongs to a name.
const SPACE = /[ \t\r\n\f]+/y;
const LINE_COMMENT = /--[^\n]*/y;
// Without the closing quote; a quote inside the string is doubled. x'00' is a blob.
const STRING = /[Xx]?'[^']*(?:''[^']*)*/y;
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

function matchAt(pattern: RegExp, text: string, position: number): RegExpExecArray | null {
  pattern.lastIndex = position;
  return pattern.exec(text);
}

const isQuote = (character: string): character is SqliteQuote => character in QUOTED;

export function tokenize(text: string, from = 0): SqliteTokens {
  const tokens: SqliteToken[] = [];
  const add = (kind: SqliteToken['kind'], value: string, start: number, end: number, isOpen = false) => tokens.push({
    kind, text: value, word: kind === 'word' ? value.toUpperCase() : '', symbol: kind === 'symbol' ? value : '', start, end, isOpen,
  });

  let position = from;
  while (position < text.length) {
    const start = position;
    const character = text[position];
    const space = matchAt(SPACE, text, position);
    if (space) {
      position = SPACE.lastIndex;
      continue;
    }
    if (character === '-' && matchAt(LINE_COMMENT, text, position)) {
      position = LINE_COMMENT.lastIndex;
      if (position === text.length) {
        return { tokens, endsInside: true };
      }
      continue;
    }
    if (character === '/' && text[position + 1] === '*') {
      const end = text.indexOf('*/', position + 2);
      if (end < 0) {
        return { tokens, endsInside: true };
      }
      position = end + 2;
      continue;
    }
    if (matchAt(STRING, text, position)) {
      position = STRING.lastIndex;
      if (position === text.length) {
        return { tokens, endsInside: true };
      }
      add('string', '', start, ++position);
      continue;
    }
    const name = isQuote(character) ? matchAt(QUOTED[character], text, position) : null;
    if (name && isQuote(character)) {
      position += name[0].length;
      const quote = closingQuote(character);
      add('name', quote === ']' ? name[1] : name[1].split(quote + quote).join(quote), start, position, name[2] === '');
      continue;
    }
    const number = matchAt(NUMBER, text, position);
    const word = number ? null : matchAt(WORD, text, position);
    const parameter = number || word ? null : matchAt(PARAMETER, text, position);
    position += (number ?? word ?? parameter)?.[0].length ?? 1;
    add(number ? 'number' : word ? 'word' : parameter ? 'parameter' : 'symbol', text.slice(start, position), start, position);
  }
  return { tokens, endsInside: false };
}

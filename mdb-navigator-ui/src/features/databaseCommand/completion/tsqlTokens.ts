// The words of a T-SQL text: what tsqlContext.ts reads instead of a syntax tree.
export interface TsqlToken {
  // go: a line that holds only GO (with a count or a comment), which separates batches.
  kind: 'word' | 'name' | 'string' | 'number' | 'symbol' | 'go';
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

export interface TsqlTokens {
  tokens: TsqlToken[];
  // The text ends inside a comment or a string.
  endsInside: boolean;
}

const SPACE = /\s+/y;
const LINE_COMMENT = /--[^\r\n]*/y;
const COMMENT_EDGE = /\/\*|\*\//g;
// Without the closing quote; a quote inside the string is doubled.
const STRING = /[Nn]?'[^']*(?:''[^']*)*/y;
// A quoted name ends at the end of its line at the latest: names with a line break are rarer than names still being typed.
const BRACKET_NAME = /\[((?:[^\]\r\n]|\]\])*)(\]?)/y;
const QUOTED_NAME = /"((?:[^"\r\n]|"")*)("?)/y;
// Also @variable, @@function and #temporary.
const WORD = /[\p{L}_@#][\p{L}\p{M}\p{N}_@#$]*/uy;
const NUMBER = /\d[\w.]*/y;
// What may follow GO on its line: a count and a comment.
const AFTER_GO = /([^\S\r\n]*\d*)[^\S\r\n]*(?:--[^\r\n]*)?(?=[\r\n]|$)/y;

function matchAt(pattern: RegExp, text: string, position: number): RegExpExecArray | null {
  pattern.lastIndex = position;
  return pattern.exec(text);
}

// Where the comment that starts at the position ends (they nest in T-SQL); -1 when it doesn't.
function commentEnd(text: string, position: number): number {
  let depth = 0;
  COMMENT_EDGE.lastIndex = position;
  for (let edge = COMMENT_EDGE.exec(text); edge !== null; edge = COMMENT_EDGE.exec(text)) {
    depth += edge[0] === '/*' ? 1 : -1;
    if (depth === 0) {
      return COMMENT_EDGE.lastIndex;
    }
  }
  return -1;
}

function startsLine(text: string, position: number): boolean {
  let before = position - 1;
  while (before >= 0 && (text[before] === ' ' || text[before] === '\t')) {
    before--;
  }
  return before < 0 || text[before] === '\n' || text[before] === '\r';
}

export function tokenize(text: string, from = 0): TsqlTokens {
  const tokens: TsqlToken[] = [];
  const add = (kind: TsqlToken['kind'], value: string, start: number, end: number, word = '', isOpen = false) =>
    tokens.push({ kind, text: value, word, symbol: kind === 'symbol' ? value : '', start, end, isOpen });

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
      position = commentEnd(text, position);
      if (position === -1) {
        return { tokens, endsInside: true };
      }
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
    const name = character === '[' ? matchAt(BRACKET_NAME, text, position) : character === '"' ? matchAt(QUOTED_NAME, text, position) : null;
    if (name) {
      position += name[0].length;
      const quote = character === '[' ? ']' : '"';
      add('name', name[1].split(quote + quote).join(quote), start, position, '', name[2] === '');
      continue;
    }
    const word = matchAt(WORD, text, position);
    if (word) {
      position = WORD.lastIndex;
      const upper = word[0].toUpperCase();
      const afterGo = upper === 'GO' && startsLine(text, start) ? matchAt(AFTER_GO, text, position) : null;
      add(afterGo ? 'go' : 'word', word[0], start, position, afterGo ? '' : upper);
      position += afterGo ? afterGo[1].length : 0;
      continue;
    }
    const number = matchAt(NUMBER, text, position);
    position += number ? number[0].length : 1;
    add(number ? 'number' : 'symbol', text.slice(start, position), start, position);
  }
  return { tokens, endsInside: false };
}

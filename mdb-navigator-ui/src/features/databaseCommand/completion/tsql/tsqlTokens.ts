// The words of a T-SQL text: what tsqlContext.ts reads instead of a syntax tree. The way through the text is in tokens.ts; here is how
// T-SQL writes its comments, strings and names, and GO.
import { matchAt, token, tokenize as tokenizeBy, type Token, type TokenRules, type Tokens } from '../tokens';

// go: a line that holds only GO (with a count or a comment), which separates batches.
export type TsqlToken = Token<'go'>;
export type TsqlTokens = Tokens<'go'>;

const COMMENT_EDGE = /\/\*|\*\//g;
// A quoted name ends at the end of its line at the latest: names with a line break are rarer than names still being typed.
const BRACKET_NAME = /\[((?:[^\]\r\n]|\]\])*)(\]?)/y;
const QUOTED_NAME = /"((?:[^"\r\n]|"")*)("?)/y;
// Also @variable, @@function and #temporary.
const WORD = /[\p{L}_@#][\p{L}\p{M}\p{N}_@#$]*/uy;
const NUMBER = /\d[\w.]*/y;
// What may follow GO on its line: a count and a comment.
const AFTER_GO = /([^\S\r\n]*\d*)[^\S\r\n]*(?:--[^\r\n]*)?(?=[\r\n]|$)/y;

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

// A quoted name, a word (or GO), a number or a symbol.
function add(tokens: TsqlToken[], text: string, start: number): number {
  const character = text[start];
  const name = character === '[' ? matchAt(BRACKET_NAME, text, start) : character === '"' ? matchAt(QUOTED_NAME, text, start) : null;
  if (name) {
    const end = start + name[0].length;
    const quote = character === '[' ? ']' : '"';
    tokens.push(token('name', name[1].split(quote + quote).join(quote), start, end, name[2] === ''));
    return end;
  }
  const word = matchAt(WORD, text, start);
  if (word) {
    const end = WORD.lastIndex;
    const afterGo = word[0].toUpperCase() === 'GO' && startsLine(text, start) ? matchAt(AFTER_GO, text, end) : null;
    tokens.push(token(afterGo ? 'go' : 'word', word[0], start, end));
    // The count belongs to GO and is no token of its own.
    return end + (afterGo ? afterGo[1].length : 0);
  }
  const number = matchAt(NUMBER, text, start);
  const end = start + (number ? number[0].length : 1);
  tokens.push(token(number ? 'number' : 'symbol', text.slice(start, end), start, end));
  return end;
}

const RULES: TokenRules<'go'> = {
  space: /\s+/y,
  lineComment: /--[^\r\n]*/y,
  // Without the closing quote; a quote inside the string is doubled.
  string: /[Nn]?'[^']*(?:''[^']*)*/y,
  commentEnd,
  add,
};

export const tokenize = (text: string, from = 0): TsqlTokens => tokenizeBy(text, from, RULES);

// The words of a MongoDB command: what mongoContext.ts reads instead of a syntax tree. As the server's MongoLexer: JavaScript's comments, texts
// and regular expressions, and nothing is ever divided, so a / that begins no comment begins an expression.
import { matchAt, token, type Token, type Tokens } from '../tokens';

// A 'name' is a text in quotes, which a key or a field's path can be. other: a regular expression, or a text in backticks.
export type MongoToken = Token<'other'>;
export type MongoTokens = Tokens<'other'>;
export type MongoQuote = '"' | "'";

const SPACE = /\s+/y;
const LINE_COMMENT = /\/\/.*/y;
// Up to the end of the line at the latest, but a backslash there goes on with the text in the next one.
const QUOTED: Record<MongoQuote, RegExp> = {
  '"': /"((?:[^"\\\r\n]|\\(?:\r\n|[^]))*)("?)/y,
  "'": /'((?:[^'\\\r\n]|\\(?:\r\n|[^]))*)('?)/y,
};
const TEMPLATE = /`(?:[^`\\]|\\[^])*(`?)/y;
// A / inside [ ] doesn't end it.
const EXPRESSION = /\/(?:[^\\/[\r\n]|\\.|\[(?:[^\]\\\r\n]|\\.)*\])*(?:(\/)[\w$]*)?/y;
const WORD = /(?:[A-Za-z_$]|\P{ASCII})(?:[\w$]|\P{ASCII})*/uy;
const NUMBER = /(?:\d|\.\d)[\w.]*/y;

const isQuote = (character: string): character is MongoQuote => character in QUOTED;

export function tokenize(text: string, from = 0): MongoTokens {
  const tokens: MongoToken[] = [];
  let position = from;
  while (position < text.length) {
    const start = position;
    const character = text[position];
    if (matchAt(SPACE, text, position)) {
      position = SPACE.lastIndex;
      continue;
    }
    if (matchAt(LINE_COMMENT, text, position)) {
      position = LINE_COMMENT.lastIndex;
      if (position === text.length) {
        return { tokens, endsInside: true };
      }
      continue;
    }
    if (text.startsWith('/*', position)) {
      const end = text.indexOf('*/', position + 2);
      if (end < 0) {
        return { tokens, endsInside: true };
      }
      position = end + 2;
      continue;
    }
    if (isQuote(character)) {
      // Matches at least the quote.
      const quoted = matchAt(QUOTED[character], text, position)!;
      position += quoted[0].length;
      tokens.push(token('name', quoted[1], start, position, quoted[2] === ''));
      continue;
    }
    const other = matchAt(character === '`' ? TEMPLATE : EXPRESSION, text, position);
    if (other) {
      position += other[0].length;
      // One that isn't closed ends here or at the end of its line, and the cursor is inside it where the text ends too.
      if (!other[1] && position === text.length) {
        return { tokens, endsInside: true };
      }
      tokens.push(token('other', '', start, position));
      continue;
    }
    const number = matchAt(NUMBER, text, position);
    const word = number ? null : matchAt(WORD, text, position);
    position += (number ?? word)?.[0].length ?? 1;
    tokens.push(token(number ? 'number' : word ? 'word' : 'symbol', text.slice(start, position), start, position));
  }
  return { tokens, endsInside: false };
}

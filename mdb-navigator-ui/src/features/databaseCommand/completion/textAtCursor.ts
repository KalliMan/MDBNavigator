// The first step of reading a text from its tokens (tokens.ts), the same for every database type that does so: the name that is being typed
// at the cursor, what a suggestion replaces, and the tokens before and after it. What those tokens mean is the type's own
// (tsql/tsqlContext.ts, sqlite/sqliteContext.ts, oracle/oracleContext.ts).
import { lengthAt, type Token, type Tokens } from './tokens';

// How much text around the cursor is read, so a script of many megabytes doesn't hold up typing (300,000 characters take about 20 ms).
// Reading then starts at a line in the middle, which is wrong if that line is inside a string, a comment or a SQLite trigger.
const TEXT_BEFORE_CURSOR = 300_000;
const TEXT_AFTER_CURSOR = 20_000;

export interface TypedName<Quote extends string> {
  // What has been typed of the name, without the quote that opened it.
  typed: string;
  quote: Quote | null;
  // What a completion replaces: this many characters before the cursor (from the quote on), and after it the rest of a quoted name.
  typedLength: number;
  restLength: number;
}

export interface TextAtCursor<Other extends string, Quote extends string> {
  // The tokens before the cursor, without the name that is being typed, and those after that name.
  before: Token<Other>[];
  after: Token<Other>[];
  name: TypedName<Quote>;
}

export interface CursorRules<Other extends string, Quote extends string> {
  tokenize: (text: string, from: number) => Tokens<Other>;
  // Reads what follows the cursor, where that makes a difference (Oracle: SET there isn't a line of SQL*Plus). Left out: tokenize.
  tokenizeAfter?: (text: string, from: number) => Tokens<Other>;
  // Whether nothing is offered directly after the token: a number, for example.
  endsWithoutList: (token: Token<Other>) => boolean;
  // Sticky: the rest of a word the cursor is in, and of a quoted name, up to its closing quote.
  restOfWord: RegExp;
  restOfQuoted: Record<Quote, RegExp>;
}

// null: nothing is offered here (inside a comment or a string, or directly after a token that endsWithoutList).
export function readAtCursor<Other extends string, Quote extends string>(
  text: string, offset: number, rules: CursorRules<Other, Quote>,
): TextAtCursor<Other, Quote> | null {
  let from = 0;
  if (offset > TEXT_BEFORE_CURSOR) {
    const lineBreak = text.indexOf('\n', offset - TEXT_BEFORE_CURSOR);
    from = lineBreak >= 0 && lineBreak < offset ? lineBreak + 1 : offset - TEXT_BEFORE_CURSOR;
  }
  const { tokens, endsInside } = rules.tokenize(text.slice(0, offset), from);
  const last = tokens[tokens.length - 1] as Token<Other> | undefined;
  if (endsInside || (last?.end === offset && rules.endsWithoutList(last))) {
    return null;
  }
  const isTyping = last !== undefined && last.end === offset && (last.kind === 'word' || last.isOpen);
  const typed = isTyping ? last.text : '';
  const quote = isTyping && last.kind === 'name' ? (text[last.start] as Quote) : null;
  const restOfName = quote !== null ? lengthAt(rules.restOfQuoted[quote], text, offset) : typed === '' ? 0 : lengthAt(rules.restOfWord, text, offset);
  return {
    before: isTyping ? tokens.slice(0, -1) : tokens,
    after: (rules.tokenizeAfter ?? rules.tokenize)(text.slice(0, offset + TEXT_AFTER_CURSOR), offset + restOfName).tokens,
    name: { typed, quote, typedLength: isTyping ? offset - last.start : 0, restLength: quote === null ? 0 : restOfName },
  };
}

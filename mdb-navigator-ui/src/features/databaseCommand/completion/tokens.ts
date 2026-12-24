// The words of a SQL text, for the database types whose text the app reads itself (tsql/tsqlTokens.ts, sqlite/sqliteTokens.ts): what their
// readers look at instead of a syntax tree. The way through the text is here, with its blanks, comments and strings; each type says how it
// writes those, and reads its own names, words and numbers.
export interface Token<Other extends string = never> {
  // Other: the kinds only one database type has, such as T-SQL's GO.
  kind: 'word' | 'name' | 'string' | 'number' | 'symbol' | Other;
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

export interface Tokens<Other extends string = never> {
  tokens: Token<Other>[];
  // The text ends inside a comment or a string.
  endsInside: boolean;
}

export interface TokenRules<Other extends string> {
  // The three patterns are sticky. The string is without its closing quote.
  space: RegExp;
  lineComment: RegExp;
  string: RegExp;
  // Where the comment that starts at the position ends; -1 when it doesn't.
  commentEnd: (text: string, position: number) => number;
  // Adds the token that starts at the position, where none of the above does (a name, a word, a number or a symbol), and returns the
  // position to go on at.
  add: (tokens: Token<Other>[], text: string, position: number) => number;
}

// What a sticky pattern finds at the position, and below how long that is (0: nothing).
export function matchAt(pattern: RegExp, text: string, position: number): RegExpExecArray | null {
  pattern.lastIndex = position;
  return pattern.exec(text);
}

export function lengthAt(pattern: RegExp, text: string, position: number): number {
  return matchAt(pattern, text, position)?.[0].length ?? 0;
}

// NoInfer: the kinds are those of the list the token goes into, not the one kind named here.
export function token<Other extends string = never>(
  kind: NoInfer<Token<Other>['kind']>, text: string, start: number, end: number, isOpen = false,
): Token<Other> {
  return { kind, text, word: kind === 'word' ? text.toUpperCase() : '', symbol: kind === 'symbol' ? text : '', start, end, isOpen };
}

export function tokenize<Other extends string>(text: string, from: number, rules: TokenRules<Other>): Tokens<Other> {
  const tokens: Token<Other>[] = [];
  let position = from;
  while (position < text.length) {
    const start = position;
    const character = text[position];
    if (matchAt(rules.space, text, position)) {
      position = rules.space.lastIndex;
      continue;
    }
    if (character === '-' && matchAt(rules.lineComment, text, position)) {
      position = rules.lineComment.lastIndex;
      if (position === text.length) {
        return { tokens, endsInside: true };
      }
      continue;
    }
    if (character === '/' && text[position + 1] === '*') {
      position = rules.commentEnd(text, position);
      if (position === -1) {
        return { tokens, endsInside: true };
      }
      continue;
    }
    if (matchAt(rules.string, text, position)) {
      position = rules.string.lastIndex;
      if (position === text.length) {
        return { tokens, endsInside: true };
      }
      tokens.push(token('string', '', start, ++position));
      continue;
    }
    position = rules.add(tokens, text, position);
  }
  return { tokens, endsInside: false };
}

// The index after the ) that closes the ( at the index.
export function afterParentheses(tokens: Token<string>[], open: number): number {
  let depth = 0;
  for (let index = open; index < tokens.length; index++) {
    depth += tokens[index].symbol === '(' ? 1 : tokens[index].symbol === ')' ? -1 : 0;
    if (depth === 0) {
      return index + 1;
    }
  }
  return tokens.length;
}

// Whether the FROM at the index belongs to IS [NOT] DISTINCT FROM, which compares two values. Not SELECT DISTINCT FROM, which is what stands
// there while the columns are still to be typed.
export function comparesValues(tokens: Token<string>[], index: number): boolean {
  return tokens[index - 1]?.word === 'DISTINCT' && ['IS', 'NOT'].includes(tokens[index - 2]?.word);
}

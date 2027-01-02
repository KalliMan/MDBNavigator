// The words of an Oracle text: what oracleStatement.ts and oracleContext.ts read instead of a syntax tree. As tsqlTokens.ts, by Oracle's
// rules: q'[…]' is a string, a name has no way to write a quote inside, comments don't nest. And the lines that end a statement without a
// semicolon: one with only a slash, and SQL*Plus' own (SET, SHOW, EXEC), as OracleScriptSplitter.cs reads them.
import { matchAt, token, tokenize as tokenizeBy, type Token, type TokenRules, type Tokens } from '../tokens';

// parameter: :id, and :new and :old in a trigger. end: a line with only a slash, or the end of a line of SQL*Plus.
export type OracleToken = Token<'parameter' | 'end'>;
export type OracleTokens = Tokens<'parameter' | 'end'>;

// A quoted name ends at the end of its line at the latest: names with a line break are rarer than names still being typed.
const QUOTED_NAME = /"([^"\r\n]*)("?)/y;
const WORD = /(?:[A-Za-z]|[^ -~\s])(?:[\w$#]|[^ -~\s])*/y;
const PARAMETER = /[:&]&?(?:[\w$#]|[^ -~\s])+/y;
// 1..10 is a range, not the number 1. and another.
const NUMBER = /(?:\d+(?:\.(?!\.)\d*)?|\.\d+)(?:[eE][+-]?\d+)?\w*/y;
const LINE_BREAK = /[\r\n]/;
// The rest of a line after REM or PROMPT, which is any text.
const LINE = /[^\r\n]*/y;

// Whether nothing but blanks stands around the character on its line.
function isAloneOnLine(text: string, position: number): boolean {
  let before = position - 1;
  while (before >= 0 && /[^\S\r\n]/.test(text[before])) {
    before--;
  }
  let after = position + 1;
  while (after < text.length && /[^\S\r\n]/.test(text[after])) {
    after++;
  }
  return (before < 0 || LINE_BREAK.test(text[before])) && (after === text.length || LINE_BREAK.test(text[after]));
}

// Without the closing quote. q'[it's]' goes up to the bracket's partner, or the same character again, with a quote right behind it; one that
// isn't closed goes to the end. In the others a quote inside is doubled.
const STRING = new RegExp([
  String.raw`[Nn]?[Qq]'(?:\[[\s\S]*?\](?=')|\([\s\S]*?\)(?=')|\{[\s\S]*?\}(?=')|<[\s\S]*?>(?=')|(?![[({<\s])([\s\S])[\s\S]*?\1(?=')|(?=\S)[\s\S]*)`,
  String.raw`[Nn]?'[^']*(?:''[^']*)*`,
].join('|'), 'y');

// startsStatement: false for a text that goes on in the middle of a statement, where SET isn't SQL*Plus' own.
export function tokenize(text: string, from = 0, startsStatement = true): OracleTokens {
  // Whether the next token begins a statement, and whether the statement is a line of SQL*Plus, which ends with it.
  let atStart = startsStatement;
  let inBlock = false;
  let isLine = false;
  let lastEnd = from;

  function add(tokens: OracleToken[], start: number): number {
    if (isLine && LINE_BREAK.test(text.slice(lastEnd, start))) {
      tokens.push(token('end', '', lastEnd, lastEnd));
      isLine = false;
      atStart = true;
    }
    const end = addToken(tokens, start);
    lastEnd = end;
    return end;
  }

  function addToken(tokens: OracleToken[], start: number): number {
    const character = text[start];
    if (character === '/' && isAloneOnLine(text, start)) {
      tokens.push(token('end', '/', start, start + 1));
      atStart = true;
      inBlock = false;
      return start + 1;
    }
    const isFirst = atStart;
    atStart = character === ';';
    // <<label>>: PL/SQL from here, as OracleScriptSplitter.cs has it.
    inBlock ||= isFirst && character === '<' && text[start + 1] === '<';
    isLine &&= !atStart;

    const name = character === '"' ? matchAt(QUOTED_NAME, text, start) : null;
    if (name) {
      tokens.push(token('name', name[1], start, start + name[0].length, name[2] === ''));
      return start + name[0].length;
    }
    const word = matchAt(WORD, text, start);
    if (word) {
      const end = start + word[0].length;
      const upper = word[0].toUpperCase();
      const next = isFirst && !inBlock ? /^\s*([\w:]*)/.exec(text.slice(end, end + 40))?.[1].toUpperCase() ?? '' : '';
      if (isFirst && !inBlock) {
        if (/^(?:REM|REMARK|PRO|PROMPT)$/.test(upper) && next !== ':') {
          // Any text, so no tokens. Where the text ends in it, one that says that nothing is offered (AT_CURSOR in oracleContext.ts).
          atStart = true;
          LINE.lastIndex = end;
          LINE.exec(text);
          if (LINE.lastIndex === text.length) {
            tokens.push(token('end', '', start, text.length));
          }
          return LINE.lastIndex;
        }
        isLine = /^(?:EXEC|EXECUTE|SHO|SHOW)$/.test(upper) || (upper === 'SET' && !/^(?:TRANSACTION|ROLE|CONSTRAINTS?)$/.test(next));
      }
      // From here to the slash, semicolons end no statement of the script, and SET or EXECUTE in it is PL/SQL's.
      inBlock ||= isFirst && (upper === 'BEGIN' || upper === 'DECLARE');
      inBlock ||= !isLine && isUnit(tokens, tokens.length, upper);
      tokens.push(token('word', word[0], start, end));
      return end;
    }
    const number = matchAt(NUMBER, text, start);
    const parameter = number ? null : matchAt(PARAMETER, text, start);
    const end = start + ((number ?? parameter)?.[0].length ?? 1);
    tokens.push(token(number ? 'number' : parameter ? 'parameter' : 'symbol', text.slice(start, end), start, end));
    return end;
  }

  const rules: TokenRules<'parameter' | 'end'> = {
    space: /\s+/y,
    lineComment: /--[^\r\n]*/y,
    string: STRING,
    commentEnd: (all, position) => {
      const end = all.indexOf('*/', position + 2);
      return end < 0 ? -1 : end + 2;
    },
    add: (tokens, _, position) => add(tokens, position),
  };
  const read = tokenizeBy(text, from, rules);
  if (isLine && !read.endsInside && LINE_BREAK.test(text.slice(lastEnd))) {
    // Nothing but blanks after the line.
    read.tokens.push(token('end', '', lastEnd, lastEnd));
  }
  return read;
}

const UNITS: ReadonlySet<string> = new Set(['PROCEDURE', 'FUNCTION', 'PACKAGE', 'TRIGGER', 'TYPE']);
const BEFORE_UNIT: ReadonlySet<string> = new Set(['OR', 'REPLACE', 'EDITIONABLE', 'NONEDITIONABLE']);

// CREATE [OR REPLACE] [EDITIONABLE] PROCEDURE: whether the word, which stands at the index or comes there, is the kind of a PL/SQL object that is
// being made.
export function isUnit(tokens: OracleToken[], index: number, word: string): boolean {
  if (!UNITS.has(word)) {
    return false;
  }
  let before = index - 1;
  while (before >= 0 && BEFORE_UNIT.has(tokens[before].word)) {
    before--;
  }
  return tokens[before]?.word === 'CREATE';
}

// A name as the server keeps it: FILM for film, Film for "Film".
export const nameOf = ({ kind, text }: Pick<OracleToken, 'kind' | 'text'>) => kind === 'name' ? text : text.toUpperCase();

// Reads MySQL text around the cursor for completion in MySQL tabs: what the parser can't see (DELIMITER, a backtick still being
// typed) and the fallbacks for what it doesn't report (CALL, an INSERT's columns, text it can't fit into a statement). Like
// statementTables.ts for PostgreSQL. Strings follow the server's default sql_mode: ' and " hold text, a backslash escapes.
import type { StatementTable } from '../statementTables';
import { scanTables, tableOf, type TableScan } from '../tableScan';
import { MYSQL_RESERVED_WORDS, unquoteMySqlIdentifier } from './mysqlWords';

const isBlank = (c: string) => c === ' ' || (c >= '\t' && c <= '\r');

// The text as the editor's parser is given it (the library's preprocessCode), with the same length and the same lines, so every
// position stays where it was:
// - A DELIMITER line becomes blanks, and the separator it sets becomes a ; with blanks after it. The parser knows only ;, and
//   without this it reads nothing of a script with procedures (as the scripts of the tree have them).
// - A backtick that its line doesn't close becomes a blank: `fi with nothing after it would be read as a name to the next
//   backtick in the script, and the parser would see nothing at all.
// The rules are those of the app's splitter (MySqlScriptSplitter.cs), simplified: a DELIMITER line it would refuse is blanked too.
export function parserText(code: string): string {
  // The library's preprocessCode and the completion service ask for the same text, one after the other, and each scan takes about
  // 100 ms on a 1 MB script, on the main thread: the last answer is kept.
  if (code !== lastCode) {
    ({ text: lastResult, silent: lastSilent } = scan(code));
    lastCode = code;
  }
  return lastResult;
}

let lastCode: string | null = null;
let lastResult = '';
let lastSilent: number[] = [];

// Whether the offset of the code is inside a comment or a string, where no name is typed: the parser still reports what would fit
// there (a table after "-- rows from ", the columns after "f." in a text), and Enter would put a name into the sentence. By the
// scan's rules: an executable comment (/*! … */) is code. Asked with the text parserText has just read, so it costs a search in
// the scan's list, not another walk through the script.
export function insideCommentOrString(code: string, offset: number): boolean {
  parserText(code);
  // The last of the ranges that begins before the offset: they are in order and none is inside another.
  let low = 0;
  let high = lastSilent.length / 2 - 1;
  while (low <= high) {
    const middle = (low + high) >> 1;
    if (lastSilent[2 * middle] < offset) {
      low = middle + 1;
    } else {
      high = middle - 1;
    }
  }
  return high >= 0 && offset < lastSilent[2 * high + 1];
}

function scan(code: string): { text: string; silent: number[] } {
  // The changes, in order of position (the scan only moves forward), put into the text at the end: a script without a DELIMITER
  // line or an open backtick is returned as it is, and one with them isn't copied character by character.
  const positions: number[] = [];
  const characters: string[] = [];
  const put = (at: number, character: string) => {
    positions.push(at);
    characters.push(character);
  };
  // The comments and strings, as pairs of offsets: a cursor is inside one when it stands after the first and before the second.
  // One that isn't closed reaches beyond the end of the script.
  const silent: number[] = [];
  let delimiter = ';';
  let statementBegun = false;
  let inExecutableComment = false;
  let i = 0;
  const blank = (from: number, to: number) => {
    for (let k = from; k < to; k++) {
      if (code[k] !== '\n' && code[k] !== '\r' && code[k] !== ' ') {
        put(k, ' ');
      }
    }
  };
  while (i < code.length) {
    const c = code[i];
    // Each test below looks at the one character first: slice, startsWith and the regular expressions would otherwise run at every
    // position of the script.
    if (!inExecutableComment && c === delimiter[0] && code.startsWith(delimiter, i)) {
      if (delimiter !== ';') {
        put(i, ';');
        blank(i + 1, i + delimiter.length);
      }
      i += delimiter.length;
      statementBegun = false;
      continue;
    }
    if (isBlank(c)) {
      i++;
      continue;
    }
    if (!statementBegun && (c === 'd' || c === 'D') && /^delimiter(?:[ \t\n\v\f\r]|$)/i.test(code.slice(i, i + 10))) {
      const lineEnd = code.indexOf('\n', i) < 0 ? code.length : code.indexOf('\n', i);
      const argument = code.slice(i + 9, lineEnd).replace(/^[ \t\v\f\r]+|[ \t\v\f\r]+$/g, '');
      const quoted = /^(['"`])(.*?)\1/.exec(argument);
      const separator = quoted ? quoted[2] : argument.split(/[ \t\v\f\r]/)[0];
      if (separator !== '' && !separator.includes('\\') && (quoted || !/^['"`]/.test(argument))) {
        delimiter = separator;
      }
      blank(i, lineEnd);
      i = lineEnd;
      continue;
    }
    // A line comment: # or -- before a blank or a control character.
    if (c === '#' || (c === '-' && code.startsWith('--', i) && (i + 2 >= code.length || code.charCodeAt(i + 2) <= 32))) {
      const start = c === '#' ? i : i + 1;
      while (i < code.length && code[i] !== '\n') {
        i++;
      }
      // The end of its line is still inside it.
      silent.push(start, i + 1);
      continue;
    }
    if (!inExecutableComment && c === '/' && /^\/\*M?!/.test(code.slice(i, i + 4))) {
      statementBegun = true;
      inExecutableComment = true;
      i += code[i + 2] === 'M' ? 4 : 3;
      continue;
    }
    if (c === '/' && code.startsWith('/*', i)) {
      const close = code.indexOf('*/', i + 2);
      silent.push(i + 1, close < 0 ? code.length + 1 : close + 2);
      i = close < 0 ? code.length : close + 2;
      continue;
    }
    statementBegun = true;
    if (inExecutableComment && c === '*' && code.startsWith('*/', i)) {
      inExecutableComment = false;
      i += 2;
      continue;
    }
    if (c === '\'' || c === '"') {
      const start = i;
      let closed = false;
      i++;
      while (i < code.length) {
        if (code[i] === '\\') {
          i += 2;
        } else if (code[i] === c && code[i + 1] === c) {
          i += 2;
        } else if (code[i] === c) {
          i++;
          closed = true;
          break;
        } else {
          i++;
        }
      }
      silent.push(start, closed ? i : code.length + 1);
      continue;
    }
    if (c === '`') {
      let k = i + 1;
      while (k < code.length && code[k] !== '\n' && (code[k] !== '`' || code[k + 1] === '`')) {
        k += code[k] === '`' ? 2 : 1;
      }
      if (k < code.length && code[k] === '`') {
        i = k + 1;
      } else {
        // Not closed on its line: the rest is read as plain text.
        put(i, ' ');
        i++;
      }
      continue;
    }
    i++;
  }
  // A character above U+FFFF (an emoji in a text or a comment: no name can hold one) is two UTF-16 units; the parser's lexer
  // reads nothing of a script with one (measured), so each unit becomes a _.
  let result = '';
  let from = 0;
  positions.forEach((at, k) => {
    result += code.slice(from, at) + characters[k];
    from = at + 1;
  });
  return { text: (positions.length === 0 ? code : result + code.slice(from)).replace(/[\uD800-\uDFFF]/g, '_'), silent };
}

// A name as written: `quoted` (a doubled backtick inside stands for one) or a plain word, which may begin with a digit (1film).
const WORD = String.raw`[\w$\u0080-\uFFFF]+`;
const NAME = String.raw`\x60(?:[^\x60]|\x60\x60)*\x60|${WORD}`;
const PART = new RegExp(NAME, 'g');

// Words that can follow a table name without being its alias: the reserved words (an alias without AS can't be one), and the
// words that begin a statement but aren't reserved: the text can hold the next one without its semicolon.
const NOT_AN_ALIAS: ReadonlySet<string> = new Set([
  ...MYSQL_RESERVED_WORDS,
  'begin', 'commit', 'deallocate', 'do', 'execute', 'flush', 'handler', 'prepare', 'reset', 'rollback', 'savepoint', 'start',
  'truncate', 'xa',
]);

// A name in backticks is a name whatever it says.
const isName = (written: string) => written.startsWith('`') || !NOT_AN_ALIAS.has(written.toLowerCase());

// How MySQL's tables are found in a text (tableScan.ts).
const SCAN: TableScan = {
  // After these a table is named. An index's ON names its table too.
  keyword: new RegExp(String.raw`\b(from|join|straight_join|update|into|using|table|create\s+(?:unique\s+|fulltext\s+|spatial\s+)?index\s[^(]*?\bon)\s+(?:(?:low_priority|ignore)\s+)*`, 'gi'),
  reference: new RegExp(String.raw`(${NAME})(?:\.(${NAME}))?`, 'y'),
  aliasWithAs: new RegExp(String.raw`\s+as\s+(${NAME})`, 'iy'),
  aliasWithoutAs: new RegExp(String.raw`\s+(${NAME})`, 'y'),
  part: PART,
  unquote: unquoteMySqlIdentifier,
  canBeAlias: isName,
  canBeTable: isName,
};

// The fallback for text the parser can't read yet, as tablesInStatement in statementTables.ts: names after FROM, JOIN, UPDATE,
// INTO, USING, TABLE and an index's ON, with an alias when one follows; lists after FROM and USING are followed.
export function tablesInStatement(statement: string): StatementTable[] {
  return scanTables(statement, SCAN);
}

const CHANGED_TABLE = new RegExp(
  String.raw`\b(?:delete\s+(?:(?:low_priority|quick|ignore)\s+)*from|update\s+(?:(?:low_priority|ignore)\s+)*)\s*(${NAME})(?:\.(?:${NAME}))?\s+[\w$\u0080-\uFFFF]*$`, 'i');

// Whether the word at the end of the text stands after the table of DELETE or UPDATE, where an alias is typed.
export function followsChangedTable(text: string): boolean {
  const match = CHANGED_TABLE.exec(text);
  return match !== null && isName(match[1]);
}

// What the word being typed can be: the rest of a plain name, or of a backtick name that isn't closed yet.
const TYPED = String.raw`(?:\x60(?:[^\x60]|\x60\x60)*|[\w$\u0080-\uFFFF]*)`;
const DOTTED = new RegExp(String.raw`(?<![\w$\x60.\u0080-\uFFFF])((?:(?:${NAME})\.)+)${TYPED}$`);

// As dottedPrefix in statementTables.ts: `a.`, `sakila`.`film`. -> the parts, unquoted; null when the cursor isn't after a dot.
export function dottedPrefix(lineBeforeCursor: string): string[] | null {
  const match = DOTTED.exec(lineBeforeCursor);
  return match ? (match[1].match(PART) ?? []).map(unquoteMySqlIdentifier) : null;
}

// A table as the parser reports it (`film`, `sakila.film`, `` `My Table` ``), with its alias. The last two parts count.
export function tableFromText(text: string, alias: string | null): StatementTable | null {
  return tableOf(text, alias, SCAN);
}

// As openQuoteRange (openQuote.ts), for a backtick: inside a name still open, the range a completion replaces, from the backtick
// to the cursor, or one further over the backtick the editor closed it with. cursorColumn is where the list was asked for, but the
// line is the editor's now: the parser's worker answers later, and letters typed meanwhile stand between the cursor and that
// backtick (`My|` typed fast). Monaco counts the range from where the list was asked for and moves it over what was typed since,
// so the closing backtick is one further whenever only name characters come before it.
export function openBacktickRange(line: string, cursorColumn: number): { startColumn: number; endColumn: number } | null {
  const before = line.slice(0, cursorColumn - 1);
  if ((before.split('`').length - 1) % 2 === 0) {
    return null;
  }
  return {
    startColumn: before.lastIndexOf('`') + 1,
    endColumn: /^[^`\s]*`/.test(line.slice(cursorColumn - 1)) ? cursorColumn + 1 : cursorColumn,
  };
}

// As spaceOpensList in statementTables.ts, and after CALL.
const NAME_INTRODUCERS = new Set([
  'from', 'join', 'into', 'update', 'table', 'select', 'where', 'and', 'or', 'on', 'by', 'set', 'having', 'call',
]);
const WORD_BEFORE_SPACES = /(?:^|[^\w$.`\u0080-\uFFFF])([A-Za-z_]+)\s+$/;

export function spaceOpensList(lineBeforeCursor: string): boolean {
  const match = WORD_BEFORE_SPACES.exec(lineBeforeCursor);
  return match !== null && NAME_INTRODUCERS.has(match[1].toLowerCase());
}

// Where a procedure is named: after CALL, DROP or ALTER PROCEDURE, SHOW CREATE PROCEDURE. The parser reports nothing there.
const PROCEDURE = new RegExp(
  String.raw`\b(?:call|(?:drop|alter)\s+procedure(?:\s+if\s+exists)?|show\s+(?:create\s+)?procedure(?:\s+code)?)\s+(?:(?:${NAME})\.)?${TYPED}$`, 'i');

export function namesProcedure(textBeforeCursor: string): boolean {
  return PROCEDURE.test(textBeforeCursor);
}

// Inside the column list of JOIN ... USING (a, b, |: there only a column's own name is allowed, in no table's name (a qualified name
// is a syntax error). The parser says only that a column fits, as it does after SET too, where a qualified name is right.
const USING_LIST = new RegExp(String.raw`\busing\s*\(\s*(?:(?:${NAME})\s*,\s*)*${TYPED}$`, 'i');

export function inUsingList(textBeforeCursor: string): boolean {
  return USING_LIST.test(textBeforeCursor);
}

// The table of INSERT or REPLACE when the cursor is in its list of columns: insert into film (title, |. The parser reports a
// table at the first name there.
const INSERT_COLUMNS = new RegExp(
  String.raw`\b(?:insert|replace)\s+(?:(?:low_priority|delayed|high_priority|ignore)\s+)*(?:into\s+)?(${NAME})(?:\.(${NAME}))?\s*\(\s*(?:(?:${NAME})\s*,\s*)*${TYPED}$`, 'i');

export function insertTarget(textBeforeCursor: string): StatementTable | null {
  const match = INSERT_COLUMNS.exec(textBeforeCursor);
  if (!match) {
    return null;
  }
  return match[2]
    ? { schema: unquoteMySqlIdentifier(match[1]), name: unquoteMySqlIdentifier(match[2]), alias: null }
    : { schema: null, name: unquoteMySqlIdentifier(match[1]), alias: null };
}

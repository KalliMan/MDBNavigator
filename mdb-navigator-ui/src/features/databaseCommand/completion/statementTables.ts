import { RESERVED_WORDS, unquoteIdentifier } from './sqlIdentifiers';
import { scanTables, tableOf, type TableScan } from './tableScan';

export interface StatementTable {
  schema: string | null;   // unquoted
  name: string;            // unquoted
  alias: string | null;    // unquoted
}

// The text of the statement the cursor is in: from the last ';' before the offset to the next ';' after it.
// Naive on purpose (a ';' inside a string splits too): it only feeds the fallback below.
export function statementAround(text: string, offset: number): string {
  const start = offset > 0 ? text.lastIndexOf(';', offset - 1) + 1 : 0;
  const next = text.indexOf(';', offset);
  return text.slice(start, next === -1 ? text.length : next);
}

// A name as written: "quoted" (a doubled quote inside stands for one) or a plain word.
const NAME = String.raw`"(?:[^"]|"")*"|[A-Za-z_][\w$]*`;

// Words that can follow a table name without being its alias. The reserved words cover most of them (an alias
// without AS can't be one); the rest are the clause words that are not reserved, and the words that begin a statement: the text
// can hold the one before, commented out or without its semicolon.
const NOT_AN_ALIAS: ReadonlySet<string> = new Set([
  ...RESERVED_WORDS,
  'where', 'on', 'join', 'left', 'right', 'inner', 'outer', 'cross', 'full', 'group', 'order', 'limit', 'set', 'values',
  'using', 'natural', 'returning', 'having', 'union', 'window', 'offset', 'fetch', 'for', 'select',
  'insert', 'update', 'delete', 'merge', 'alter', 'drop', 'truncate',
]);

const PART = new RegExp(NAME, 'g');

// How PostgreSQL's tables are found in a text (tableScan.ts).
const SCAN: TableScan = {
  // CREATE INDEX names its table after ON, which elsewhere begins a condition.
  keyword: new RegExp(String.raw`\b(from|join|update|into|using|create\s+(?:unique\s+)?index\s[^(]*?\bon)\s+(?:only\s+)?`, 'gi'),
  reference: new RegExp(String.raw`(${NAME})(?:\s*\.\s*(${NAME}))?`, 'iy'),
  aliasWithAs: new RegExp(String.raw`\s+as\s+(${NAME})`, 'iy'),
  // Without AS only a plain word, and not a clause word.
  aliasWithoutAs: /\s+([A-Za-z_][\w$]*)/y,
  part: PART,
  unquote: unquoteIdentifier,
  canBeAlias: written => !NOT_AN_ALIAS.has(written.toLowerCase()),
  // Whatever name follows the keyword is taken for one.
  canBeTable: () => true,
};

// The fallback for text the parser can't read yet: names after from / join / update / into / using and an index's on, with
// an alias when one follows. Comma-separated lists after `from` and `using` (`from a x, b y`) are followed too.
export function tablesInStatement(statement: string): StatementTable[] {
  return scanTables(statement, SCAN);
}

const CHANGED_TABLE = new RegExp(String.raw`\b(?:delete\s+from|update|merge\s+into)\s+(?:only\s+)?(${NAME})(?:\.(?:${NAME}))?\s+[\w$]*$`, 'i');

// Whether the word at the end of the text stands after the table of DELETE, UPDATE or MERGE, where an alias is typed.
export function followsChangedTable(text: string): boolean {
  const match = CHANGED_TABLE.exec(text);
  return match !== null && !NOT_AN_ALIAS.has(match[1].toLowerCase());
}

// A chain of "name." pieces ending the text, then whatever partial word is being typed after the last dot.
const DOTTED = new RegExp(String.raw`(?<![\w$".])((?:(?:${NAME})\.)+)(?:"[^"]*|[\w$]*)$`);

// What stands directly before the cursor when it ends in a dot: `a.`, `public.actor.`, `"My Schema".` -> the parts,
// unquoted. The partial word after the last dot is not part of it. null when the cursor is not after a dotted prefix.
export function dottedPrefix(lineBeforeCursor: string): string[] | null {
  const match = DOTTED.exec(lineBeforeCursor);
  if (!match) {
    return null;
  }
  return (match[1].match(PART) ?? []).map(unquoteIdentifier);
}

// A table as the parser reports it: its text is the name as written (`actor`, `public.actor`, `"My Schema"."T"`),
// with the alias beside it. Only the last two parts count (a catalog in front is the connected database anyway).
export function tableFromText(text: string, alias: string | null): StatementTable | null {
  return tableOf(text, alias, SCAN);
}

// The parser's tables first, then the fallback's that are not among them.
export function mergeTables(primary: StatementTable[], fallback: StatementTable[]): StatementTable[] {
  const key = (t: StatementTable) => [t.schema ?? '', t.name, t.alias ?? ''].join('\u0000');
  const seen = new Set(primary.map(key));
  const merged = [...primary];
  for (const table of fallback) {
    if (!seen.has(key(table))) {
      seen.add(key(table));
      merged.push(table);
    }
  }
  return merged;
}

// Words after which a name is the next thing typed.
const NAME_INTRODUCERS = new Set([
  'from', 'join', 'into', 'update', 'table', 'select', 'where', 'and', 'or', 'on', 'by', 'set', 'having', 'returning',
]);
const WORD_BEFORE_SPACES = /(?:^|[^\w$."])([A-Za-z_][\w$]*)\s+$/;

// Whether a typed space may open the list: only directly after a word that introduces a name. After a name the next
// thing typed is an alias, `where` or Enter, and an open list would make Enter insert a name nobody asked for.
export function spaceOpensList(lineBeforeCursor: string): boolean {
  const match = WORD_BEFORE_SPACES.exec(lineBeforeCursor);
  return match !== null && NAME_INTRODUCERS.has(match[1].toLowerCase());
}

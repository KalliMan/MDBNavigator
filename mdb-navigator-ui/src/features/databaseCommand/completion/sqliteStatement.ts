// Where a SQLite statement starts and ends, and the tables it names, read from its words (sqliteTokens.ts).
import type { SqliteToken } from './sqliteTokens';
import { SQLITE_KEYWORDS, SQLITE_RESERVED_WORDS, sqliteNameKey } from './sqliteWords';

export interface SqliteTable {
  // Only main has names here: temp's aren't known.
  schema: string | null;
  name: string;
  alias: string | null;
  // json_each(…)
  isCall?: boolean;
}

export interface SqliteTrigger {
  // null: not written yet.
  table: SqliteTable | null;
  // What the rows it sees are called: new, old or both.
  rows: ('new' | 'old')[];
}

export interface Statement {
  // Without EXPLAIN [QUERY PLAN] in front.
  tokens: SqliteToken[];
  // The index of the first token after the cursor; the token before it is what the cursor follows.
  cursor: number;
  // The trigger this statement makes or belongs to: a trigger's body has statements of its own.
  trigger: SqliteTrigger | null;
}

const KEYWORDS: ReadonlySet<string> = new Set(SQLITE_KEYWORDS);

export const sameName = (a: string, b: string) => sqliteNameKey(a) === sqliteNameKey(b);

export function isName(token: SqliteToken | undefined): token is SqliteToken {
  return token !== undefined && (token.kind === 'name' || (token.kind === 'word' && !SQLITE_RESERVED_WORDS.has(token.word)));
}

// An alias without AS: from film left join … has none.
const isBareAlias = (token: SqliteToken | undefined) => isName(token) && !KEYWORDS.has(token.word);

// The index after the ) that closes the ( at the index.
function afterParentheses(tokens: SqliteToken[], open: number): number {
  let depth = 0;
  for (let index = open; index < tokens.length; index++) {
    depth += tokens[index].symbol === '(' ? 1 : tokens[index].symbol === ')' ? -1 : 0;
    if (depth === 0) {
      return index + 1;
    }
  }
  return tokens.length;
}

// The name at the index, with its schema, and the index after it. Not over the cursor: what follows it is not yet part of the name.
function nameAt(tokens: SqliteToken[], index: number, cursor: number): { table: SqliteTable; next: number } | null {
  const first = tokens[index] as SqliteToken | undefined;
  if (!isName(first) || index === cursor) {
    return null;
  }
  const second = tokens[index + 2] as SqliteToken | undefined;
  return tokens[index + 1]?.symbol === '.' && index + 1 !== cursor && index + 2 !== cursor && isName(second)
    ? { table: { schema: first.text, name: second.text, alias: null }, next: index + 3 }
    : { table: { schema: null, name: first.text, alias: null }, next: index + 1 };
}

const isTrigger = (tokens: SqliteToken[], start: number) => tokens[start]?.word === 'CREATE'
  && tokens[['TEMP', 'TEMPORARY'].includes(tokens[start + 1]?.word) ? start + 2 : start + 1]?.word === 'TRIGGER';

// What CREATE TRIGGER says before BEGIN.
function triggerOf(tokens: SqliteToken[], start: number, end: number, cursor: number): SqliteTrigger {
  const on = tokens.findIndex((token, index) => index > start && index < end && token.word === 'ON');
  const event = tokens.slice(start, on < 0 ? end : on).find(token => ['INSERT', 'UPDATE', 'DELETE'].includes(token.word))?.word;
  return {
    table: on < 0 ? null : nameAt(tokens, on + 1, cursor)?.table ?? null,
    rows: event === 'INSERT' ? ['new'] : event === 'DELETE' ? ['old'] : ['new', 'old'],
  };
}

// The statement around the cursor. A semicolon ends one; those of a trigger's body are inside CREATE TRIGGER … BEGIN … END, and count here
// each for itself.
export function statementAt(tokens: SqliteToken[], cursor: number): Statement {
  let start = 0;
  let trigger: SqliteTrigger | null = null;
  let inBody = false;
  let end = 0;
  for (; end < tokens.length; end++) {
    const { word, symbol } = tokens[end];
    if (!inBody && word === 'BEGIN' && isTrigger(tokens, start)) {
      if (end >= cursor) {
        break;
      }
      trigger = triggerOf(tokens, start, end, cursor);
      inBody = true;
      start = end + 1;
    } else if (inBody && word === 'END' && end === start) {
      if (end >= cursor) {
        break;
      }
      inBody = false;
      trigger = null;
    } else if (symbol === ';') {
      if (end >= cursor) {
        break;
      }
      start = end + 1;
    }
  }
  trigger ??= isTrigger(tokens, start) ? triggerOf(tokens, start, end, cursor) : null;
  if (tokens[start]?.word === 'EXPLAIN' && start < cursor) {
    start++;
    start += tokens[start]?.word === 'QUERY' && tokens[start + 1]?.word === 'PLAN' && start + 1 < cursor ? 2 : 0;
  }
  return { tokens: tokens.slice(start, end), cursor: cursor - start, trigger };
}

// The CTEs of WITH a AS (…), b (x, y) AS (…) at the index, and the index of what follows them.
function readCtes(tokens: SqliteToken[], at: number): { names: string[]; next: number } {
  const names: string[] = [];
  let next = at;
  if (tokens[next]?.word !== 'WITH') {
    return { names, next };
  }
  next += tokens[next + 1]?.word === 'RECURSIVE' ? 2 : 1;
  while (isName(tokens[next])) {
    names.push(tokens[next].text);
    next++;
    if (tokens[next]?.symbol === '(') {
      next = afterParentheses(tokens, next);
    }
    next += tokens[next]?.word === 'AS' ? 1 : 0;
    next += tokens[next]?.word === 'NOT' ? 1 : 0;
    next += tokens[next]?.word === 'MATERIALIZED' ? 1 : 0;
    if (tokens[next]?.symbol !== '(') {
      break;
    }
    next = afterParentheses(tokens, next);
    if (tokens[next]?.symbol !== ',') {
      break;
    }
    next++;
  }
  return { names, next };
}

export function cteNames(tokens: SqliteToken[]): string[] {
  return tokens.flatMap((token, index) => token.word === 'WITH' ? readCtes(tokens, index).names : []);
}

// The word that says what the statement does: its first, the one after WITH … AS (…), and of CREATE VIEW v AS SELECT … the SELECT, once the
// cursor is behind it.
export function verbOf({ tokens, cursor }: Statement): { word: string; at: number } {
  let at = 0;
  if (tokens[0]?.word === 'CREATE') {
    let depth = 0;
    const as = tokens.findIndex(token => {
      depth += token.symbol === '(' ? 1 : token.symbol === ')' ? -1 : 0;
      return depth === 0 && token.word === 'AS';
    });
    at = as >= 0 && as < cursor ? as + 1 : 0;
  }
  const { next } = readCtes(tokens, at);
  return { word: next < cursor ? tokens[next]?.word ?? '' : '', at: next };
}

// Whether the FROM at the index belongs to IS [NOT] DISTINCT FROM, which compares two values. Not SELECT DISTINCT FROM, which is what stands
// there while the columns are still to be typed.
export function comparesValues(tokens: SqliteToken[], index: number): boolean {
  return tokens[index - 1]?.word === 'DISTINCT' && ['IS', 'NOT'].includes(tokens[index - 2]?.word);
}

export interface TableReference extends SqliteTable {
  // The word before it: FROM (also for a list's further tables), JOIN, UPDATE, …
  after: string;
  // The index of its name, and the one after it, its brackets and its alias.
  at: number;
  end: number;
}

// The words that end a list of tables.
const AFTER_FROM: ReadonlySet<string> = new Set([
  'SELECT', 'SET', 'WHERE', 'GROUP', 'HAVING', 'WINDOW', 'ORDER', 'LIMIT', 'UNION', 'EXCEPT', 'INTERSECT', 'RETURNING', 'VALUES',
]);

const STARTS_QUERY: ReadonlySet<string> = new Set(['SELECT', 'VALUES', 'WITH']);

// Whether FROM or JOIN stands before the index.
const isListBefore = (tokens: SqliteToken[], index: number) =>
  tokens[index - 1]?.word === 'JOIN' || (tokens[index - 1]?.word === 'FROM' && !comparesValues(tokens, index - 1));

// The tables the statement names, with their aliases. ON names one in CREATE INDEX i ON t only: a trigger's statements have the table
// from triggerOf.
export function tableReferences({ tokens, cursor }: Statement): TableReference[] {
  const references: TableReference[] = [];
  if (isTrigger(tokens, 0)) {
    return references;
  }
  const isIndex = tokens[0]?.word === 'CREATE' && tokens.slice(1, 3).some(token => token.word === 'INDEX');
  // For each open bracket, whether its text is in a list of tables, where a comma brings the next one.
  const inFrom = [false];
  for (let index = 0; index < tokens.length; index++) {
    const { word, symbol } = tokens[index];
    const isListed = inFrom[inFrom.length - 1];
    // FROM (film f JOIN actor a ON …): brackets around tables, not around a query or a function's values.
    const isJoined = symbol === '(' && !STARTS_QUERY.has(tokens[index + 1]?.word)
      && (isListBefore(tokens, index) || (isListed && [',', '('].includes(tokens[index - 1]?.symbol)));
    if (symbol === '(') {
      inFrom.push(isJoined);
      if (!isJoined) {
        continue;
      }
    }
    if (symbol === ')') {
      if (inFrom.length > 1) {
        inFrom.pop();
      }
      continue;
    }
    const isFrom = word === 'FROM' && !comparesValues(tokens, index);
    if (isFrom || AFTER_FROM.has(word)) {
      inFrom[inFrom.length - 1] = isFrom;
    }

    const isList = isFrom || word === 'JOIN' || isJoined || (symbol === ',' && isListed);
    const isChange = word === 'INTO' || word === 'TABLE' || (word === 'ON' && isIndex)
      // Not ON UPDATE CASCADE
      || (word === 'UPDATE' && tokens[index - 1]?.word !== 'ON');
    if (!isList && !isChange) {
      continue;
    }
    // UPDATE OR IGNORE t
    const at = word === 'UPDATE' && tokens[index + 1]?.word === 'OR' ? index + 3 : index + 1;
    const isQuery = tokens[at]?.symbol === '(';
    const named = isQuery ? null : nameAt(tokens, at, cursor);
    if (!named) {
      // Also a query in brackets: its own tables are found on the way through it, and its columns aren't known.
      continue;
    }
    const { table } = named;
    let { next } = named;
    const isCall = isList && tokens[next]?.symbol === '(';
    if (isCall) {
      next = afterParentheses(tokens, next);
    }
    // The cursor may stand between the name and the next word, which then isn't its alias.
    const aliasAt = next === cursor ? -1 : tokens[next]?.word === 'AS' ? next + 1 : isList && isBareAlias(tokens[next]) ? next : -1;
    const alias = aliasAt >= 0 && aliasAt !== cursor && isName(tokens[aliasAt]) ? tokens[aliasAt].text : null;
    references.push({ ...table, alias, isCall, after: word === '' ? 'FROM' : word, at, end: alias === null ? next : aliasAt + 1 });
  }
  return references;
}

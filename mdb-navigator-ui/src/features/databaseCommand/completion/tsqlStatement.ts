// Where a T-SQL statement starts and ends, and the tables it names, read from its words (tsqlTokens.ts).
import type { TsqlToken } from './tsqlTokens';
import { TSQL_RESERVED_WORDS } from './tsqlWords';

export interface TsqlTable {
  // null: the connected database.
  database: string | null;
  schema: string | null;
  name: string;
  alias: string | null;
}

// Words that start a statement wherever they stand, except where statementAt says otherwise. T-SQL needs no semicolon
// between statements, so these words are what separates them.
const STATEMENT_WORDS: ReadonlySet<string> = new Set([
  'SELECT', 'INSERT', 'UPDATE', 'DELETE', 'MERGE', 'SET', 'DECLARE', 'EXEC', 'EXECUTE', 'IF', 'ELSE', 'WHILE', 'BEGIN',
  'END', 'PRINT', 'RETURN', 'CREATE', 'ALTER', 'DROP', 'TRUNCATE', 'USE', 'RAISERROR', 'OPEN', 'CLOSE', 'FETCH',
  'DEALLOCATE', 'GRANT', 'DENY', 'REVOKE', 'COMMIT', 'ROLLBACK', 'WAITFOR', 'KILL', 'GOTO', 'BREAK', 'CONTINUE', 'SAVE',
]);
export const DATA_WORDS: ReadonlySet<string> = new Set(['INSERT', 'UPDATE', 'DELETE', 'MERGE']);
// After these, INSERT, UPDATE, DELETE and MERGE are part of the statement: MERGE's THEN UPDATE, ON DELETE CASCADE, FOR UPDATE,
// a trigger's AFTER INSERT, and the join hint LEFT MERGE JOIN.
export const BEFORE_INNER_DATA_WORD: ReadonlySet<string> = new Set(['THEN', 'ON', 'FOR', 'AFTER', 'OF', 'INNER', 'LEFT', 'RIGHT', 'FULL', 'OUTER']);
// CREATE, ALTER and DROP name one of these kinds of object.
export const OBJECT_WORDS: ReadonlySet<string> = new Set([
  'TABLE', 'VIEW', 'PROC', 'PROCEDURE', 'FUNCTION', 'INDEX', 'TRIGGER', 'SCHEMA', 'TYPE', 'DATABASE', 'USER',
]);
const SET_OPERATORS: ReadonlySet<string> = new Set(['UNION', 'ALL', 'EXCEPT', 'INTERSECT']);

export interface Statement {
  tokens: TsqlToken[];
  // The index of the first token after the cursor; the token before it is what the cursor follows.
  cursor: number;
  // The word that starts it, and its index; after WITH … AS ( … ), the word that follows the CTEs. '' when there is none yet.
  verb: string;
  verbAt: number;
}

// The statement around the cursor, in the batch's tokens.
export function statementAt(tokens: TsqlToken[], cursor: number): Statement {
  let start = 0;
  let verb = '';
  let verbAt = 0;
  // The next SELECT, INSERT, … belongs to this statement: after WITH … AS ( … ) and INSERT INTO … ( … ).
  let awaitsQuery = false;
  // The next SET belongs to this statement (UPDATE … SET).
  let awaitsSet = false;
  let openCases = 0;

  let index = 0;
  for (; index < tokens.length; index++) {
    const { word, symbol } = tokens[index];
    const before = index > start ? tokens[index - 1] : null;
    const isInner = before !== null && (before.symbol === '(' || before.symbol === '.');

    if (word === 'CASE') {
      openCases++;
      continue;
    }
    if (word === 'END' && openCases > 0) {
      openCases--;
      continue;
    }
    if (word === 'VALUES' || (verb === 'INSERT' && (word === 'EXEC' || word === 'EXECUTE'))) {
      // INSERT has its rows; a SELECT after them is the next statement.
      awaitsQuery = false;
      continue;
    }
    // WITH starts CTEs only at the start of a statement; elsewhere it is a table hint or an option.
    if (word === 'WITH' && (before === null || before.word === 'AS' || before.word === 'BEGIN')) {
      awaitsQuery = true;
      continue;
    }

    let starts = symbol === ';' && before !== null;
    if (STATEMENT_WORDS.has(word) && !isInner) {
      if (word === 'SELECT') {
        starts = !awaitsQuery && !(before && (SET_OPERATORS.has(before.word) || before.word === 'FOR'));
        if (before?.word === 'FOR') {
          // DECLARE c CURSOR FOR SELECT …: one statement, but from here on it reads as a SELECT.
          verb = word;
          verbAt = index;
        }
      } else if (DATA_WORDS.has(word)) {
        starts = !awaitsQuery && !(before && BEFORE_INNER_DATA_WORD.has(before.word));
      } else if (word === 'SET') {
        starts = !awaitsSet && before?.word !== 'UPDATE' && before?.word !== 'DELETE';
        awaitsSet = false;
      } else if (word === 'ELSE') {
        starts = openCases === 0;
      } else if (word === 'FETCH') {
        starts = before?.word !== 'ROW' && before?.word !== 'ROWS';
      } else if (word === 'IF') {
        // DROP TABLE IF EXISTS t
        starts = !before || !OBJECT_WORDS.has(before.word);
      } else if (word === 'DROP' || word === 'ALTER') {
        // ALTER TABLE t ALTER COLUMN c, ALTER TABLE t DROP COLUMN c
        starts = verb !== 'ALTER';
      } else if (word === 'EXECUTE' || word === 'EXEC') {
        // CREATE PROCEDURE … WITH EXECUTE AS OWNER
        starts = before?.word !== 'WITH';
      } else {
        starts = true;
      }
      if (starts && index >= cursor) {
        break;
      }
      const isAwaited = awaitsQuery && (word === 'SELECT' || DATA_WORDS.has(word));
      if (starts || isAwaited) {
        awaitsQuery = word === 'INSERT';
        awaitsSet = word === 'UPDATE';
      }
      if (starts || (isAwaited && verb !== 'INSERT')) {
        verb = word;
        verbAt = index;
      }
    }
    if (starts) {
      if (index >= cursor) {
        break;
      }
      openCases = 0;
      start = symbol === ';' ? index + 1 : index;
      if (symbol === ';') {
        verb = '';
        awaitsQuery = false;
        awaitsSet = false;
      }
    }
  }
  return { tokens: tokens.slice(start, index), cursor: cursor - start, verb, verbAt: verbAt - start };
}

// Words that can stand where a name or an alias would, but are neither, though SQL Server doesn't reserve them.
const NOT_A_NAME: ReadonlySet<string> = new Set([
  'APPLY', 'CATCH', 'MATCHED', 'NEXT', 'OFFSET', 'ONLY', 'OUTPUT', 'PARTITION', 'ROWS', 'THROW', 'TIES', 'TRY', 'USING',
  'WINDOW',
]);

export function isName(token: TsqlToken | undefined): token is TsqlToken {
  return token !== undefined && (token.kind === 'name' || (token.kind === 'word' && !TSQL_RESERVED_WORDS.has(token.word) && !NOT_A_NAME.has(token.word)));
}

// The index after the ) that closes the ( at the index.
function afterParentheses(tokens: TsqlToken[], open: number): number {
  let depth = 0;
  for (let index = open; index < tokens.length; index++) {
    depth += tokens[index].symbol === '(' ? 1 : tokens[index].symbol === ')' ? -1 : 0;
    if (depth === 0) {
      return index + 1;
    }
  }
  return tokens.length;
}

// Whether the FROM at the index belongs to IS [NOT] DISTINCT FROM, which compares two values. Not SELECT DISTINCT FROM,
// which is what stands there while the columns are still to be typed.
export function comparesValues(tokens: TsqlToken[], index: number): boolean {
  return tokens[index - 1]?.word === 'DISTINCT' && ['IS', 'NOT'].includes(tokens[index - 2]?.word);
}

export interface TableReference extends TsqlTable {
  // The word before it: FROM, JOIN, UPDATE, …
  after: string;
  at: number;
}

const TABLE_WORDS: ReadonlySet<string> = new Set([
  'FROM', 'JOIN', 'APPLY', 'USING', 'UPDATE', 'DELETE', 'INSERT', 'INTO', 'MERGE', 'TABLE',
]);
const ALIASABLE: ReadonlySet<string> = new Set(['FROM', 'JOIN', 'APPLY', 'USING', 'MERGE', 'INTO']);

// The tables the statement names, with their aliases: after FROM (also a comma-separated list), JOIN, UPDATE and so on.
// A name of four parts is on another server and left out.
export function tableReferences({ tokens, cursor }: Statement): TableReference[] {
  const references: TableReference[] = [];
  for (let index = 0; index < tokens.length; index++) {
    const after = tokens[index].word;
    if (!TABLE_WORDS.has(after) || (after === 'FROM' && comparesValues(tokens, index))) {
      continue;
    }
    let next = index + 1;
    if (tokens[next]?.word === 'TOP' && tokens[next + 1]?.symbol === '(') {
      // UPDATE TOP (10) t, DELETE TOP (10) t
      next = afterParentheses(tokens, next + 1);
    }
    for (;;) {
      const parts: string[] = [];
      const at = next;
      if (tokens[next]?.symbol === '(') {
        next = afterParentheses(tokens, next);
      } else {
        while (isName(tokens[next]) && next !== cursor) {
          parts.push(tokens[next].text);
          next++;
          if (tokens[next]?.symbol !== '.') {
            break;
          }
          next++;
          if (tokens[next]?.symbol === '.') {
            // database..table
            parts.push('');
            next++;
          }
        }
        if (parts.length === 0) {
          break;
        }
        if (after !== 'INTO' && after !== 'INSERT' && after !== 'TABLE' && tokens[next]?.symbol === '(') {
          // A function's arguments, or FROM t (NOLOCK).
          next = afterParentheses(tokens, next);
        }
      }

      let alias: string | null = null;
      // The cursor may stand between the name and the next word, which then isn't its alias.
      if (ALIASABLE.has(after) && next !== cursor) {
        const aliasAt = tokens[next]?.word === 'AS' ? next + 1 : next;
        if (isName(tokens[aliasAt]) && aliasAt !== cursor) {
          alias = tokens[aliasAt].text;
          next = aliasAt + 1;
        }
        if (tokens[next]?.word === 'WITH' && tokens[next + 1]?.symbol === '(') {
          // WITH (NOLOCK)
          next = afterParentheses(tokens, next + 1);
        }
      }
      if (parts.length > 0 && parts.length < 4) {
        const [name, schema, database] = [...parts].reverse();
        references.push({ database: database ?? null, schema: schema || null, name, alias, after, at });
      }
      if (after !== 'FROM' || tokens[next]?.symbol !== ',') {
        break;
      }
      next++;
    }
  }
  return references;
}

export const sameName = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

// The CTEs of WITH a AS (…), b (x, y) AS (…).
export function cteNames(tokens: TsqlToken[]): string[] {
  const names: string[] = [];
  const start = tokens.findIndex((token, index) => token.word === 'WITH' && (index === 0 || tokens[index - 1].word === 'AS'));
  let next = start + 1;
  while (start >= 0 && isName(tokens[next])) {
    names.push(tokens[next].text);
    next++;
    if (tokens[next]?.symbol === '(') {
      next = afterParentheses(tokens, next);
    }
    if (tokens[next]?.word !== 'AS' || tokens[next + 1]?.symbol !== '(') {
      break;
    }
    next = afterParentheses(tokens, next + 1);
    if (tokens[next]?.symbol !== ',') {
      break;
    }
    next++;
  }
  return names;
}

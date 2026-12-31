// What fits at the cursor of an Oracle text. As sqliteContext.ts for SQLite: the editor's libraries have no parser for Oracle, so this reads
// the words around the cursor. It is not a parser and follows no syntax. What it doesn't know: the columns of CTEs, of queries in brackets, of
// table functions, of records and cursors (it knows the names of CTEs and variables), the types that a package or a schema declares, and which
// tables belong to which subquery (a statement's tables count everywhere in it, as for the other database types).
import { readAtCursor, type CursorRules, type TypedName } from '../textAtCursor';
import { cteNames, isName, isValueFrom, statementAt, tableReferences, verbOf, type OracleTable, type OracleLocalName, type Statement, type TableReference } from './oracleStatement';
import { nameOf, tokenize, type OracleToken } from './oracleTokens';
import {
  ORACLE_ATTRIBUTES, ORACLE_FUNCTIONS, ORACLE_TYPES, ORACLE_WORDS, ORACLE_WORDS_AFTER_TABLE, ORACLE_WORDS_AFTER_VALUE, ORACLE_WORDS_IN_DECLARATION,
  ORACLE_WORDS_IN_HEADER, ORACLE_WORDS_LIKE_ALIASES,
} from './oracleWords';

// What can come next. source: a table or view to read from. relation: a table or view. object: anything that has rights. ownColumn: a column of
// one table, without the table's name (INSERT INTO t (…), UPDATE t SET …). joinColumn: USING (…). expression: columns, functions, variables and
// keywords. call: a statement of PL/SQL, which can be a procedure's name. type: a type, and in PL/SQL a table, for film.title%TYPE. attribute:
// what stands behind a %. variable: only a variable (INTO v). keyword: only a keyword. declaration: a new name, or a keyword. afterName: a name or
// a value just ended, so a keyword or an alias follows.
export type OraclePosition =
  'source' | 'relation' | 'object' | 'procedure' | 'function' | 'package' | 'ownColumn' | 'joinColumn' | 'expression' | 'call' | 'type' | 'attribute'
  | 'variable' | 'keyword' | 'declaration' | 'afterName';

// With what has been typed of the name, and what a completion replaces.
export interface OracleCursor extends TypedName<'"'> {
  position: OraclePosition;
  // A typed space may open the list here: the cursor directly follows a word that introduces a name.
  opensOnSpace: boolean;
  // The names before the dots in front of the cursor, as the server keeps them. null: no dot.
  dotted: string[] | null;
  // The statement's tables. Of a trigger's row (:new.title) that row's table under this name.
  tables: OracleTable[];
  // ownColumn: the table.
  own: OracleTable | null;
  // The statement's CTEs, offered where a table fits.
  ctes: OracleLocalName[];
  variables: string[];
  // The keywords that fit, in the case of what is being typed.
  keywords: string[];
  // Whether the cursor is in PL/SQL.
  inBlock: boolean;
}

// The words that open a list, such as SELECT a, b. Not ON: after FROM a JOIN b ON a.x = b.x, comes a table.
const LIST_WORDS: ReadonlySet<string> = new Set(['SELECT', 'FROM', 'WHERE', 'BY', 'SET', 'HAVING', 'VALUES', 'RETURNING', 'WITH', 'INTO']);

// Walks back from the index over balanced brackets to the word that opened the list the cursor is in, or to an open (.
function listStart(tokens: OracleToken[], from: number): number {
  let depth = 0;
  for (let index = from; index >= 0; index--) {
    const { symbol, word } = tokens[index];
    if (symbol === ')') {
      depth++;
    } else if (symbol === '(') {
      if (depth === 0) {
        return index;
      }
      depth--;
    } else if (depth === 0 && LIST_WORDS.has(word)) {
      return index;
    }
  }
  return -1;
}

// The index of the ( that the index is in; -1: none.
function openBracket(tokens: OracleToken[], from: number): number {
  let depth = 0;
  for (let index = from; index >= 0; index--) {
    depth += tokens[index].symbol === ')' ? 1 : tokens[index].symbol === '(' ? -1 : 0;
    if (depth < 0) {
      return index;
    }
  }
  return -1;
}

// The index of the first part of the name that ends at the index: of sakila.film, sakila's.
function nameStart(tokens: OracleToken[], end: number): number {
  return end >= 2 && tokens[end - 1].symbol === '.' && isName(tokens[end - 2]) ? end - 2 : end;
}

// After these a keyword comes next, not a name.
const BEFORE_KEYWORD: ReadonlySet<string> = new Set([
  'ADD', 'AFTER', 'ALTER', 'ASC', 'BEFORE', 'BULK', 'COMMIT', 'CONNECT', 'CREATE', 'CROSS', 'CURRENT', 'DEFERRABLE', 'DESC', 'DROP', 'EACH', 'EXCEPT', 'EXIT',
  'EXPLAIN', 'FETCH', 'FOREIGN', 'FULL', 'GRANT', 'GROUP', 'IMMEDIATE', 'INNER', 'INSERT', 'INSTEAD', 'INTERSECT', 'IS', 'LEFT', 'LOCK', 'MATCHED',
  'MERGE', 'MINUS', 'NATURAL', 'NULLS', 'OFFSET', 'ORDER', 'OUTER', 'PARTITION', 'PRIMARY', 'RENAME', 'REVOKE', 'RIGHT', 'ROLLBACK', 'SIBLINGS', 'START',
  'TRUNCATE', 'UNION', 'WITHIN',
]);
// After these a value comes next, though most of them could be names.
const BEFORE_VALUE: ReadonlySet<string> = new Set(['CASE', 'ELSIF', 'ESCAPE', 'EXISTS', 'IF', 'RETURN', 'RETURNING', 'USING', 'WHEN', 'WHILE']);
// These are a value or end something, as a name does.
const LIKE_A_NAME: ReadonlySet<string> = new Set(['NULL', 'NOCOPY']);
// After these a new name comes next, or one the list doesn't have: a savepoint, a constraint, a user.
const BEFORE_OTHER_NAME: ReadonlySet<string> = new Set([
  'COLLATE', 'CONSTRAINT', 'CURSOR', 'GOTO', 'IDENTIFIED', 'PRAGMA', 'RAISE', 'SAVEPOINT', 'SUBTYPE', 'SYNONYM', 'TO', 'TYPE', 'INDEX', 'TRIGGER', 'SEQUENCE',
  'TABLESPACE',
]);
const ROUTINE_KINDS: Readonly<Record<string, OraclePosition>> = { PROCEDURE: 'procedure', FUNCTION: 'function', PACKAGE: 'package' };

// What can follow the token at the index; null when nothing the list knows does (a new name, for example). verb: of the statement.
function positionAfter({ tokens, section, isQuery }: Statement, index: number, verb: string): OraclePosition | null {
  const again = (at: number) => positionAfter({ tokens, section, cursor: 0, variables: [] }, at, verb);
  const token = tokens[index] as OracleToken | undefined;
  const before = tokens[index - 1] as OracleToken | undefined;
  if (!token) {
    return isQuery ? 'keyword' : section === 'body' ? 'call' : section === 'declaration' ? 'declaration' : 'keyword';
  }
  const first = tokens[0].word;
  const isDefining = verb === 'CREATE' || verb === 'ALTER';
  // In a declaration a type or an option follows the name, not an alias.
  const afterName = isDefining && section !== 'header' ? 'keyword' : 'afterName';
  if (token.kind !== 'symbol' && token.kind !== 'word') {
    return isNewName(tokens, index, section) ? 'type' : afterName;
  }

  switch (token.symbol) {
    case '':
      break;
    case ')':
      return afterName;
    case '%':
      return 'attribute';
    case '@':
      // A database link.
      return null;
    case '*':
      // All columns, or a multiplication.
      return before && (['SELECT', 'DISTINCT', 'UNIQUE', 'ALL'].includes(before.word) || [',', '(', '.'].includes(before.symbol)) ? 'afterName' : 'expression';
    case ',': {
      if (section === 'header') {
        // The next parameter; BEFORE UPDATE OF a, b
        return openBracket(tokens, index - 1) >= 0 ? null : 'ownColumn';
      }
      const start = listStart(tokens, index - 1);
      return start < 0 ? 'expression' : again(start);
    }
    case '(': {
      const word = before?.word ?? '';
      if (section === 'header' || (section === 'declaration' && (first === 'CURSOR' || first === 'TYPE'))) {
        // New parameters, and the fields of a record.
        return null;
      }
      if (word === 'KEY' || word === 'UNIQUE') {
        // Of a table that is being created, or the one that is changed.
        return first === 'ALTER' ? 'ownColumn' : null;
      }
      if (word === 'ADD' && first === 'ALTER') {
        // New columns.
        return null;
      }
      if (word === 'USING') {
        return verb === 'MERGE' ? 'expression' : 'joinColumn';
      }
      if (word === 'SET' || word === 'INSERT') {
        // UPDATE t SET (a, b) = …; MERGE's INSERT (…)
        return 'ownColumn';
      }
      if (ORACLE_TYPES.includes(word) && !ORACLE_FUNCTIONS.includes(word)) {
        // VARCHAR2(
        return null;
      }
      const introducer = isName(before) ? tokens[nameStart(tokens, index - 1) - 1]?.word : '';
      // INSERT INTO film f (
      const isAliased = isName(before) && isName(tokens[index - 2]) && tokens[nameStart(tokens, index - 2) - 1]?.word === 'INTO';
      if (introducer === 'INTO' || introducer === 'REFERENCES' || isAliased) {
        return 'ownColumn';
      }
      // CREATE TABLE t (…), CREATE VIEW v (…) and WITH a (…) name new columns.
      return (first === 'CREATE' && (introducer === 'TABLE' || introducer === 'VIEW')) || introducer === 'WITH' ? null : 'expression';
    }
    default:
      return 'expression';
  }

  const { word } = token;
  // Behind a % or a dot it is a name, whatever it says.
  if (before?.symbol === '%' || before?.symbol === '.') {
    return afterName;
  }
  // A column is often called TYPE.
  if (word === 'TYPE' && section !== 'declaration' && index > 0 && !['CREATE', 'ALTER', 'DROP'].includes(verb)) {
    return afterName;
  }
  switch (word) {
    case 'FROM':
      return isValueFrom(tokens, index, openBracket(tokens, index - 1)) ? 'expression' : before?.word === 'DELETE' ? 'relation' : 'source';
    case 'JOIN': case 'APPLY':
      return 'source';
    case 'USING':
      return verb === 'MERGE' ? 'source' : before?.kind === 'word' && !isName(before) ? 'keyword' : 'expression';
    case 'INTO':
      // SELECT a INTO v, RETURNING a INTO v, FETCH c INTO v
      return verb === 'MERGE' || (verb === 'INSERT' && !tokens.slice(0, index).some(other => other.word === 'RETURNING')) ? 'relation' : 'variable';
    case 'REFERENCES':
      return 'relation';
    case 'OPEN': case 'CLOSE': case 'FETCH':
      return index === 0 && section === 'body' ? 'variable' : word === 'FETCH' ? 'keyword' : afterName;
    case 'EXEC': case 'EXECUTE': case 'CALL':
      return section === 'body' || first === 'GRANT' || first === 'REVOKE' ? 'keyword' : index === 0 ? 'call' : afterName;
    case 'UPDATE': case 'DELETE':
      // FOR UPDATE, THEN UPDATE SET, BEFORE UPDATE ON t, GRANT UPDATE ON t, ON DELETE CASCADE
      return tokens.findIndex(({ word: other }) => other === word) === index && verb === word ? 'relation' : 'keyword';
    case 'SET':
      // ON DELETE SET NULL
      return verb === 'UPDATE' || verb === 'MERGE' ? 'ownColumn' : 'keyword';
    case 'FOR':
      // FOR UPDATE, OPEN c FOR SELECT. FOR i IN 1..n names a new variable.
      return section === 'body' && index === 0 ? null : 'keyword';
    case 'OF':
      // CREATE TRIGGER r BEFORE UPDATE OF a, b ON t; FOR UPDATE OF a; INSTEAD OF INSERT; IS TABLE OF number
      return section === 'header' ? before?.word === 'UPDATE' ? 'ownColumn' : 'keyword' : section === 'declaration' ? 'type' : 'expression';
    case 'OR':
      return first === 'CREATE' && index === 1 || section === 'header' ? 'keyword' : 'expression';
    case 'COLUMN':
      if (first === 'COMMENT') {
        return 'relation';
      }
      // ALTER TABLE t DROP COLUMN c; ADD names a new one.
      return first === 'ALTER' && before?.word !== 'ADD' ? 'ownColumn' : null;
    case 'MODIFY':
      return first === 'ALTER' ? 'ownColumn' : afterName;
    case 'ON':
      if (section === 'header') {
        return 'relation';
      }
      return first === 'GRANT' || first === 'REVOKE' ? 'object' : first === 'COMMENT' ? 'keyword' : first === 'CREATE' && verb === 'CREATE' ? 'relation' : 'expression';
    case 'AS':
      // A new name, except in CAST(x AS type), CREATE VIEW v AS and CREATE PROCEDURE p AS.
      return ['CAST', 'TREAT', 'XMLCAST'].includes(tokens[openBracket(tokens, index) - 1]?.word) ? 'type' : first === 'CREATE' && verb !== 'SELECT' ? 'keyword' : null;
    case 'WITH':
      // START WITH; elsewhere the names of CTEs.
      return before?.word === 'START' ? 'expression' : null;
    case 'ALL':
      return before?.word === 'UNION' ? 'keyword' : 'expression';
    case 'NOT':
      return before?.word === 'IS' ? 'keyword' : 'expression';
    case 'BY':
      return first === 'ALTER' || first === 'CREATE' && verb === 'CREATE' && before?.word === 'IDENTIFIED' ? null : 'expression';
    case 'RETURN':
      return section === 'header' ? 'type' : 'expression';
    case 'CONSTANT': case 'OUT':
      return section === 'declaration' || section === 'header' ? 'type' : afterName;
    case 'IN':
      return section === 'header' ? 'type' : 'expression';
    case 'DEFAULT':
      return 'expression';
    case 'ROW': case 'ROWS': case 'FIRST': case 'NEXT':
      return afterName;
    case 'IMMEDIATE':
      return first === 'EXECUTE' ? 'expression' : afterName;
    case 'END':
      // Of CASE … END, a value.
      return index === 0 ? 'keyword' : afterName;
    case 'BODY':
      return first === 'DROP' || first === 'ALTER' ? 'package' : null;
    case 'TABLE':
      return first === 'CREATE' ? null : ['ALTER', 'DROP', 'TRUNCATE', 'LOCK', 'COMMENT'].includes(first) ? 'relation' : 'keyword';
    case 'VIEW':
      return first === 'ALTER' || first === 'DROP' ? 'relation' : null;
    case 'PROCEDURE': case 'FUNCTION': case 'PACKAGE':
      return first === 'ALTER' || first === 'DROP' ? ROUTINE_KINDS[word] : null;
  }
  if (LIKE_A_NAME.has(word)) {
    return word === 'NOCOPY' && section === 'header' ? 'type' : afterName;
  }
  if (BEFORE_OTHER_NAME.has(word)) {
    return null;
  }
  if (BEFORE_VALUE.has(word)) {
    return 'expression';
  }
  if (BEFORE_KEYWORD.has(word)) {
    return 'keyword';
  }
  if (!isName(token)) {
    return ORACLE_TYPES.includes(word) ? afterName : 'expression';
  }
  return isNewName(tokens, index, section) ? 'type' : index === 0 && section === 'sql' ? 'keyword' : afterName;
}

// Whether the name at the index is a new one that its type follows: a variable, a parameter, a record's field, a column of CREATE TABLE and of
// ALTER TABLE t ADD.
function isNewName(tokens: OracleToken[], index: number, section: Statement['section']): boolean {
  const before = tokens[index - 1] as OracleToken | undefined;
  const first = tokens[0].word;
  const isListed = before?.symbol === '(' || before?.symbol === ',';
  if (section === 'header') {
    return isListed && openBracket(tokens, index - 1) >= 0;
  }
  if (section === 'declaration') {
    return index === 0 || (isListed && openBracket(tokens, index - 1) >= 0 && ['TYPE', 'CURSOR'].includes(first));
  }
  if (first === 'ALTER') {
    return before?.word === 'ADD' || (before?.symbol === '(' && tokens[index - 2]?.word === 'ADD');
  }
  const open = openBracket(tokens, index - 1);
  return first === 'CREATE' && isListed && open > 0 && tokens[nameStart(tokens, open - 1) - 1]?.word === 'TABLE';
}

// After one of these words and a space, the list opens by itself, where a name fits.
const OPENS_ON_SPACE: ReadonlySet<string> = new Set([
  'FROM', 'JOIN', 'INTO', 'UPDATE', 'TABLE', 'VIEW', 'REFERENCES', 'SELECT', 'WHERE', 'AND', 'OR', 'ON', 'BY', 'SET', 'HAVING', 'RETURNING', 'COLUMN', 'OF',
  'EXEC', 'EXECUTE', 'CALL', 'PROCEDURE', 'FUNCTION', 'PACKAGE', 'USING',
]);

const AT_CURSOR: CursorRules<'parameter' | 'end', '"'> = {
  tokenize: (text, from) => tokenize(text, from),
  tokenizeAfter: (text, from) => tokenize(text, from, false),
  // Enter after a line with only a slash makes a line break.
  endsWithoutList: token => token.kind === 'number' || token.kind === 'parameter' || token.kind === 'end',
  restOfWord: /(?:[\w$#]|[^ -~\s])*/y,
  // The rest of a quoted name the cursor is in, up to its closing quote. Not over characters that say it is something else.
  restOfQuoted: { '"': /[^"\r\n'(),;=]*"/y },
};

// In lower case unless the typed word begins with a capital: then Enter after a whole word finds nothing to change and makes a line break
// (acceptSuggestionOnEnter in DatabaseCommand.tsx).
const startsLow = (typed: string) => /^\p{Ll}/u.test(typed);

// afterTable: the words that can follow the table that ends at the cursor; null when none does.
function keywordsFor(position: OraclePosition, typed: string, afterTable: readonly string[] | null, isInHeader: boolean): string[] {
  const begin = (words: readonly string[]) => typed.length === 1 ? [] : words.filter(word => word.startsWith(typed.toUpperCase()));
  let words: readonly string[] = [];
  switch (position) {
    case 'keyword': case 'expression': case 'call':
      words = ORACLE_WORDS;
      break;
    case 'type':
      words = [...ORACLE_TYPES, 'CONSTANT', 'IN', 'OUT'];
      break;
    case 'attribute':
      words = ORACLE_ATTRIBUTES;
      break;
    // Only those that begin with at least two typed letters: most aliases are shorter, and the list would turn o and Enter into ON.
    case 'afterName':
      words = afterTable ? begin(afterTable).filter(word => typed.length !== 2 || !ORACLE_WORDS_LIKE_ALIASES.has(word))
        : begin(isInHeader ? [...ORACLE_WORDS_AFTER_VALUE, ...ORACLE_WORDS_IN_HEADER] : ORACLE_WORDS_AFTER_VALUE);
      break;
    case 'declaration':
      words = begin(ORACLE_WORDS_IN_DECLARATION);
      break;
  }
  return startsLow(typed) ? words.map(word => word.toLowerCase()) : [...words];
}

// Behind a table that is read (FROM, JOIN) some of the words never fit, and would turn a short alias and Enter into one: from rental re.
// RETURNING does behind DELETE FROM t.
function wordsAfterTable(table: TableReference, verb: string): readonly string[] {
  if (table.after !== 'FROM' && table.after !== 'JOIN') {
    return ORACLE_WORDS_AFTER_TABLE;
  }
  const changesRows = verb === 'DELETE' || verb === 'UPDATE';
  return ORACLE_WORDS_AFTER_TABLE.filter(word => !['SELECT', 'SET', 'VALUES'].includes(word) && (word !== 'RETURNING' || changesRows));
}

// Whether RETURNING stands before the cursor, not in brackets: only the changed row is left to read.
const isReturning = ({ tokens, cursor }: Statement) => {
  const at = tokens.findIndex(token => token.word === 'RETURNING');
  return at >= 0 && at < cursor && openBracket(tokens, at) < 0;
};

const isExecLine = ({ tokens, section }: Statement, offset: number) =>
  section === 'sql' && ['EXEC', 'EXECUTE'].includes(tokens[0]?.word) && tokens[0].start < offset && tokens[1]?.word !== 'IMMEDIATE';

// null: nothing is offered here (inside a comment or a string, in a number, for a new name).
export function readOracle(text: string, offset: number): OracleCursor | null {
  const atCursor = readAtCursor(text, offset, AT_CURSOR);
  if (!atCursor) {
    return null;
  }
  const { before: script, after: rest, name } = atCursor;
  const { typed, quote } = name;

  let statement = statementAt([...script, ...rest], script.length);
  if (isExecLine(statement, offset)) {
    // A line of SQL*Plus ends with its line. Before the cursor the tokens say so; behind it nothing knows how the line began.
    const lineEnd = text.slice(offset).search(/[\r\n]/);
    statement = lineEnd < 0 ? statement : statementAt([...script, ...rest.filter(token => token.start < offset + lineEnd)], script.length);
  }
  const { tokens, section, trigger } = statement;
  const verb = verbOf(statement);

  // The names before the dots: F, SAKILA.FILM, :NEW
  const dotted: string[] = [];
  let nameAt = statement.cursor;
  while (tokens[nameAt - 1]?.symbol === '.') {
    const owner = tokens[nameAt - 2] as OracleToken | undefined;
    if (owner?.kind !== 'name' && owner?.kind !== 'word' && owner?.kind !== 'parameter') {
      return null;
    }
    dotted.unshift(nameOf(owner));
    nameAt -= 2;
  }

  const introducer = tokens[nameAt - 1] as OracleToken | undefined;
  let position = positionAfter(statement, nameAt - 1, verb.word);
  if (position === null) {
    return null;
  }
  if (dotted[0]?.startsWith(':') || (dotted.length > 0 && ['keyword', 'afterName', 'declaration', 'variable'].includes(position))) {
    // Whatever it is, the names before the dot say what follows it.
    position = 'expression';
  }

  // FROM sakila.| : what stands before the dot is a schema or a table still being named, not yet a table of the statement.
  const references: TableReference[] = tableReferences(statement).filter(table => dotted.length === 0 || table.at !== nameAt);
  const ctes = cteNames(tokens);
  const isCteName = (name: string) => ctes.some(cte => cte.name === name);
  const isCte = (table: OracleTable) => table.schema === null && isCteName(table.name);
  const known = references.filter(table => !isCte(table));

  // What the statement changes: UPDATE t, INSERT INTO t, DELETE FROM t, MERGE INTO t, ALTER TABLE t.
  const changed = references.find(table => table.at > verb.at && ['INTO', 'UPDATE', 'DELETE', 'TABLE', 'ON'].includes(table.after))
    ?? (verb.word === 'DELETE' ? references.find(table => table.after === 'FROM') : undefined) ?? null;
  let tables: OracleTable[] = known;
  if (changed && isReturning(statement)) {
    tables = [changed];
  } else if (verb.word === 'INSERT' && position === 'expression') {
    // INSERT INTO t SELECT |: only the query's own tables have columns here.
    tables = known.filter(table => table.after !== 'INTO');
  }

  if (position === 'expression' && dotted.length === 1 && !tables.some(table => (table.alias ?? table.name) === dotted[0])) {
    if (trigger !== undefined && /^:(?:NEW|OLD|PARENT)$/.test(dotted[0])) {
      tables = trigger ? [{ ...trigger, alias: dotted[0] }] : [];
    } else if (dotted[0].startsWith(':') || isCteName(dotted[0]) || references.some(table => isCte(table) && table.alias === dotted[0])) {
      // Their columns aren't known, and those of a table with that name would be wrong.
      return null;
    }
  } else if (dotted[0]?.startsWith(':')) {
    return null;
  }

  let own: OracleTable | null = changed && !isCte(changed) ? changed : null;
  if (position === 'ownColumn') {
    if (section === 'header') {
      own = trigger ?? null;
    }
    const start = introducer?.symbol === ',' ? listStart(tokens, nameAt - 2) : nameAt - 1;
    if (tokens[start]?.symbol === '(' && isName(tokens[start - 1])) {
      const at = nameStart(tokens, start - 1);
      if (tokens[at - 1]?.word === 'REFERENCES') {
        own = { schema: null, name: nameOf(tokens[start - 1]), alias: null, written: '' };
      } else if (tokens[at - 1]?.word === 'INTO') {
        // INSERT ALL INTO a (…) INTO b (…)
        own = references.find(table => table.at === at) ?? own;
      }
    }
  }

  const followed = references.find(table => table.end === nameAt);

  return {
    position,
    opensOnSpace: introducer !== undefined && nameAt === statement.cursor && position !== 'keyword' && OPENS_ON_SPACE.has(introducer.word),
    dotted: dotted.length > 0 ? dotted : null,
    tables: tables.map(({ schema, name, alias, written }) => ({ schema, name, alias, written })),
    own: own && { schema: own.schema, name: own.name, alias: null, written: own.written },
    ctes: position === 'relation' || position === 'source' ? ctes : [],
    variables: statement.variables,
    keywords: dotted.length > 0 || quote !== null || (position === 'call' && introducer !== undefined) ? []
      : keywordsFor(position, typed, followed ? wordsAfterTable(followed, verb.word) : null, section === 'header'),
    inBlock: section !== 'sql',
    ...name,
  };
}

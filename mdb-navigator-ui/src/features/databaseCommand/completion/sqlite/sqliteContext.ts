// What fits at the cursor of a SQLite text. As tsqlContext.ts for SQL Server: the editor's libraries have no SQLite parser, so this reads the
// words around the cursor. It is not a parser and follows no syntax. What it doesn't know: the columns of CTEs, of queries in brackets, of
// temporary tables and of a table that is being created (it knows their names), and which tables belong to which subquery (a statement's
// tables count everywhere in it, as for the other database types).
import {
  comparesValues, cteNames, isName, sameName, statementAt, tableReferences, verbOf, type SqliteTable, type Statement, type TableReference,
} from './sqliteStatement';
import { tokenize, type SqliteQuote, type SqliteToken } from './sqliteTokens';
import {
  SQLITE_WORDS, SQLITE_WORDS_AFTER_BRACKET, SQLITE_WORDS_AFTER_TABLE, SQLITE_WORDS_AFTER_VALUE, SQLITE_WORDS_IN_EXPRESSION, SQLITE_WORDS_IN_WINDOW,
} from './sqliteWords';

// What can come next. source: a table or view to read from, or a table function. relation: a table or view. ownColumn: a column of one table,
// without the table's name (INSERT INTO t (…), UPDATE t SET …). joinColumn: USING (…). expression: columns, functions and keywords.
// keyword: only a keyword. afterName: a name or a value just ended, so a keyword or an alias follows.
export type SqlitePosition = 'source' | 'relation' | 'ownColumn' | 'joinColumn' | 'expression' | 'keyword' | 'afterName';

// A name the text itself makes, or a row it can read: a CTE, a temporary table, new.
export interface SqliteLocalName {
  name: string;
  detail: string;
}

export interface SqliteCursor {
  position: SqlitePosition;
  // A typed space may open the list here: the cursor directly follows a word that introduces a name.
  opensOnSpace: boolean;
  // The names before the dots in front of the cursor. null: no dot.
  dotted: string[] | null;
  // The statement's tables. Of a trigger's row (new.a) or excluded.a, that row's table under this name.
  tables: SqliteTable[];
  // ownColumn: the table.
  own: SqliteTable | null;
  // Offered where a table fits.
  localTables: SqliteLocalName[];
  // Offered where a column fits: new and old in a trigger, excluded after ON CONFLICT.
  rows: SqliteLocalName[];
  // The keywords that fit, in the case of what is being typed.
  keywords: string[];
  // A type is the likeliest of them: after the name of a new column, and in CAST(x AS.
  typesFirst: boolean;
  // What has been typed of the name, without the quote that opened it.
  typed: string;
  quote: SqliteQuote | null;
  // What a completion replaces: this many characters before the cursor (from the quote on), and after it the rest of a quoted name.
  typedLength: number;
  restLength: number;
}

// How much text around the cursor is read, so a script of many megabytes doesn't hold up typing. Reading then starts at a line in the middle,
// which is wrong if that line is inside a string, a comment or a trigger.
const TEXT_BEFORE_CURSOR = 300_000;
const TEXT_AFTER_CURSOR = 20_000;

// The words that open a list, such as SELECT a, b. Not ON: after FROM a JOIN b ON a.x = b.x, comes a table.
const LIST_WORDS: ReadonlySet<string> = new Set([
  'SELECT', 'FROM', 'WHERE', 'BY', 'SET', 'HAVING', 'VALUES', 'RETURNING', 'WITH', 'WINDOW', 'OF',
]);

// Walks back from the index over balanced brackets to the word that opened the list the cursor is in, or to an open (.
function listStart(tokens: SqliteToken[], from: number): number {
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
    } else if (depth === 0 && LIST_WORDS.has(word) && !(word === 'FROM' && comparesValues(tokens, index))) {
      return index;
    }
  }
  return -1;
}

// The index of the ( that the index is in; -1: none.
function openBracket(tokens: SqliteToken[], from: number): number {
  let depth = 0;
  for (let index = from; index >= 0; index--) {
    depth += tokens[index].symbol === ')' ? 1 : tokens[index].symbol === '(' ? -1 : 0;
    if (depth < 0) {
      return index;
    }
  }
  return -1;
}

// The index of the first part of the name that ends at the index: of main.film, main's.
function nameStart(tokens: SqliteToken[], end: number): number {
  return end >= 2 && tokens[end - 1].symbol === '.' && isName(tokens[end - 2]) ? end - 2 : end;
}

// After these a keyword comes next, not a name.
const BEFORE_KEYWORD: ReadonlySet<string> = new Set([
  'ADD', 'AFTER', 'ALTER', 'ASC', 'AUTOINCREMENT', 'BEFORE', 'BEGIN', 'COMMIT', 'CONFLICT', 'CREATE', 'CROSS', 'DEFAULT', 'DEFERRABLE', 'DELETE',
  'DESC', 'DO', 'DROP', 'EXCEPT', 'FOREIGN', 'FULL', 'GROUP', 'IF', 'INNER', 'INSERT', 'INSTEAD', 'INTERSECT', 'LEFT', 'NATURAL', 'NULLS',
  'ORDER', 'OUTER', 'PARTITION', 'PRIMARY', 'RIGHT', 'TRANSACTION', 'UNION', 'UNIQUE', 'USING',
]);
// After these a value comes next, though SQLite would take them as a name too. After the reserved words not named anywhere here as well.
const BEFORE_VALUE: ReadonlySet<string> = new Set(['BY', 'GLOB', 'LIKE', 'MATCH', 'OFFSET']);
// These are a value or end something, as a name does.
const LIKE_A_NAME: ReadonlySet<string> = new Set([
  'CURRENT_DATE', 'CURRENT_TIME', 'CURRENT_TIMESTAMP', 'FALSE', 'ISNULL', 'NOTHING', 'NOTNULL', 'NULL', 'TRUE',
]);
// After these a new name comes next, or one the list doesn't have: a savepoint, a constraint, a collation.
const BEFORE_OTHER_NAME: ReadonlySet<string> = new Set(['COLLATE', 'CONSTRAINT', 'RECURSIVE', 'RELEASE', 'SAVEPOINT', 'TO', 'WINDOW', 'WITH']);
const OBJECT_WORDS: ReadonlySet<string> = new Set(['TABLE', 'VIEW', 'INDEX', 'TRIGGER']);

// What can follow the token at the index; null when nothing the list knows does (a new name, for example). verb: of the statement.
function positionAfter(tokens: SqliteToken[], index: number, verb: string): SqlitePosition | null {
  const token = tokens[index] as SqliteToken | undefined;
  const before = tokens[index - 1] as SqliteToken | undefined;
  if (!token) {
    return 'keyword';
  }
  const first = tokens[0].word;
  if (first === 'PRAGMA') {
    // The names of the settings aren't in the list. PRAGMA table_info(film)
    return token.symbol === '(' ? 'relation' : null;
  }
  // In a declaration a type or an option follows the name, not an alias.
  const afterName = verb === 'CREATE' || verb === 'ALTER' ? 'keyword' : 'afterName';
  if (token.kind !== 'symbol' && token.kind !== 'word') {
    return afterName;
  }

  switch (token.symbol) {
    case '':
      break;
    case ')':
      return afterName;
    case '*':
      // All columns, or a multiplication.
      return before && (['SELECT', 'DISTINCT', 'ALL', 'RETURNING'].includes(before.word) || [',', '(', '.'].includes(before.symbol))
        ? 'afterName' : 'expression';
    case ',': {
      const start = listStart(tokens, index - 1);
      return start < 0 ? 'expression' : positionAfter(tokens, start, verb);
    }
    case '(': {
      const word = before?.word ?? '';
      if (word === 'KEY' || word === 'UNIQUE') {
        // The columns of a table that is being created
        return null;
      }
      if (word === 'USING') {
        return verb === 'CREATE' ? null : 'joinColumn';
      }
      if (word === 'CONFLICT' || word === 'SET') {
        return 'ownColumn';
      }
      const introducer = isName(before) ? tokens[nameStart(tokens, index - 1) - 1]?.word : '';
      if (introducer === 'INTO' || introducer === 'REFERENCES') {
        return 'ownColumn';
      }
      // CREATE TABLE t (…), CREATE TABLE IF NOT EXISTS t (…), CREATE VIEW v (…) name new columns; so does WITH a (…).
      return introducer === 'TABLE' || introducer === 'VIEW' || introducer === 'WITH' || introducer === 'RECURSIVE'
        || (introducer === 'EXISTS' && first === 'CREATE') ? null : 'expression';
    }
    default:
      return 'expression';
  }

  const { word } = token;
  switch (word) {
    case 'FROM':
      return comparesValues(tokens, index) ? 'expression' : before?.word === 'DELETE' ? 'relation' : 'source';
    case 'JOIN':
      return 'source';
    case 'INTO': case 'REFERENCES':
      return 'relation';
    case 'UPDATE':
      // DO UPDATE SET, AFTER UPDATE ON t, ON UPDATE CASCADE
      return before && ['DO', 'BEFORE', 'AFTER', 'OF', 'ON'].includes(before.word) ? 'keyword' : 'relation';
    case 'OR':
      return before && ['UPDATE', 'INSERT'].includes(before.word) ? 'keyword' : 'expression';
    case 'ABORT': case 'FAIL': case 'IGNORE': case 'REPLACE': case 'ROLLBACK':
      if (before?.word === 'OR') {
        return tokens[index - 2]?.word === 'UPDATE' ? 'relation' : 'keyword';
      }
      if (index === 0 || before?.symbol === ')') {
        // The statement REPLACE, also after WITH a AS (…)
        return 'keyword';
      }
      break;
    case 'EXISTS':
      // DROP TABLE IF EXISTS t; CREATE TABLE IF NOT EXISTS t
      return first === 'DROP' ? positionAfter(tokens, index - 2, verb) : first === 'CREATE' && tokens[index - 2]?.word === 'IF' ? null : 'expression';
    case 'SET':
      // ON DELETE SET NULL
      return verb === 'CREATE' || first === 'ALTER' ? 'keyword' : 'ownColumn';
    case 'OF':
      if (first === 'CREATE') {
        // CREATE TRIGGER r UPDATE OF a, b ON t; INSTEAD OF INSERT
        return before?.word === 'UPDATE' ? 'ownColumn' : 'keyword';
      }
      break;
    case 'COLUMN':
      if (first === 'ALTER') {
        // ALTER TABLE t DROP COLUMN c; ADD COLUMN names a new one.
        return before?.word === 'ADD' ? null : 'ownColumn';
      }
      break;
    case 'ON':
      // CREATE INDEX i ON t, CREATE TRIGGER r AFTER INSERT ON t
      return first !== 'CREATE' ? 'expression' : ['INDEX', 'TRIGGER'].some(kind => tokens.slice(1, 3).some(made => made.word === kind)) ? 'relation' : 'keyword';
    case 'AS':
      // A new name, except in CAST(x AS type) and CREATE VIEW v AS.
      return tokens[listStart(tokens, index) - 1]?.word === 'CAST' || (first === 'CREATE' && verb === '') ? 'keyword' : null;
    case 'ALL':
      return before?.word === 'UNION' ? 'keyword' : 'expression';
    case 'END':
      // Of CASE … END, a value.
      return index === 0 ? 'keyword' : afterName;
  }
  if (OBJECT_WORDS.has(word) && ['CREATE', 'ALTER', 'DROP'].includes(first)) {
    // An index's and a trigger's name isn't in the list.
    return first !== 'CREATE' && (word === 'TABLE' || word === 'VIEW') ? 'relation' : null;
  }
  if (LIKE_A_NAME.has(word)) {
    return afterName;
  }
  if (BEFORE_OTHER_NAME.has(word)) {
    return null;
  }
  if (BEFORE_VALUE.has(word)) {
    return before?.word === 'INDEXED' ? null : 'expression';
  }
  if (index === 0 && isName(token)) {
    return word === 'ANALYZE' || word === 'REINDEX' ? 'relation' : 'keyword';
  }
  return BEFORE_KEYWORD.has(word) ? 'keyword' : isName(token) ? afterName : 'expression';
}

// After one of these words and a space, the list opens by itself, where a name fits.
const OPENS_ON_SPACE: ReadonlySet<string> = new Set([
  'FROM', 'JOIN', 'INTO', 'UPDATE', 'TABLE', 'VIEW', 'REFERENCES', 'SELECT', 'WHERE', 'AND', 'OR', 'ON', 'BY', 'SET', 'HAVING', 'RETURNING',
  'COLUMN', 'OF',
]);

const REST_OF_WORD = /(?:[\w$]|\P{ASCII})*/uy;
// The rest of a quoted name the cursor is in, up to its closing quote. Not over characters that say it is something else.
const REST_OF_QUOTED: Record<SqliteQuote, RegExp> = {
  '"': /[^"\r\n'(),;=]*"/y,
  '`': /[^`\r\n'(),;=]*`/y,
  '[': /[^[\]\r\n'(),;=]*\]/y,
};

function lengthAt(pattern: RegExp, text: string, position: number): number {
  pattern.lastIndex = position;
  return pattern.exec(text)?.[0].length ?? 0;
}

// In lower case unless the typed word begins with a capital: then Enter after a whole word finds nothing to change and makes a line break
// (acceptSuggestionOnEnter in DatabaseCommand.tsx).
const startsLow = (typed: string) => /^\p{Ll}/u.test(typed);

// What can follow the finished name or value that ends before the index.
function wordsAfterName(tokens: SqliteToken[], end: number, references: TableReference[]): readonly string[] {
  const table = references.find(reference => reference.end === end);
  if (table) {
    return SQLITE_WORDS_AFTER_TABLE[table.after === 'INTO' || table.after === 'UPDATE' ? table.after : 'source'];
  }
  const open = openBracket(tokens, end - 1);
  // OVER (…), and of WINDOW w AS (…) the list that begins with WINDOW: WITH a AS (…) has the same words in front.
  const inWindow = open > 0 && (tokens[open - 1].word === 'OVER' || (tokens[open - 1].word === 'AS' && tokens[listStart(tokens, open - 1)]?.word === 'WINDOW'));
  if (tokens[end - 1]?.symbol !== ')') {
    return inWindow ? [...SQLITE_WORDS_AFTER_VALUE, ...SQLITE_WORDS_IN_WINDOW] : SQLITE_WORDS_AFTER_VALUE;
  }
  // A query in brackets is a table: FROM (…), JOIN (…) and, in the list of FROM, (…).
  const before = openBracket(tokens, end - 2) - 1;
  const introducer = tokens[before]?.symbol === ',' ? tokens[listStart(tokens, before - 1)]?.word : tokens[before]?.word;
  return introducer === 'FROM' || introducer === 'JOIN' ? SQLITE_WORDS_AFTER_TABLE.source
    : [...SQLITE_WORDS_AFTER_VALUE, ...SQLITE_WORDS_AFTER_BRACKET, ...(inWindow ? SQLITE_WORDS_IN_WINDOW : [])];
}

// Whether the keyword at the index is most likely a type: CREATE TABLE t (a |, ALTER TABLE t ADD [COLUMN] a |, CAST(a AS |.
function fitsType(tokens: SqliteToken[], index: number): boolean {
  const before = tokens[index - 1] as SqliteToken | undefined;
  if (before?.word === 'AS') {
    return tokens[listStart(tokens, index - 1) - 1]?.word === 'CAST';
  }
  const introducer = tokens[index - 2] as SqliteToken | undefined;
  if (!isName(before) || !introducer) {
    return false;
  }
  if (tokens[0].word === 'ALTER') {
    return introducer.word === 'ADD' ? before.word !== 'COLUMN' : introducer.word === 'COLUMN' && tokens[index - 3]?.word === 'ADD';
  }
  const open = openBracket(tokens, index - 1);
  const table = open < 0 ? '' : tokens[nameStart(tokens, open - 1) - 1]?.word;
  return tokens[0].word === 'CREATE' && (table === 'TABLE' || table === 'EXISTS') && (introducer.symbol === ',' || introducer.symbol === '(');
}

// After a name only those that begin with at least two typed letters: most aliases are shorter, and the list would turn o and Enter into ON.
function keywordsFor(position: SqlitePosition, typed: string, afterName: () => readonly string[]): string[] {
  const words = position === 'keyword' ? SQLITE_WORDS
    : position === 'expression' ? SQLITE_WORDS_IN_EXPRESSION
      : position === 'afterName' && typed.length !== 1 ? afterName().filter(word => word.startsWith(typed.toUpperCase())) : [];
  return startsLow(typed) ? words.map(word => word.toLowerCase()) : [...words];
}

// CREATE TEMP TABLE t and CREATE TEMP VIEW v anywhere in the script before the cursor.
function temporaryTables(tokens: SqliteToken[]): string[] {
  const names = new Map<string, string>();
  tokens.forEach((token, index) => {
    if (token.word !== 'CREATE' || !['TEMP', 'TEMPORARY'].includes(tokens[index + 1]?.word) || !['TABLE', 'VIEW'].includes(tokens[index + 2]?.word)) {
      return;
    }
    const at = index + (tokens[index + 3]?.word === 'IF' ? 6 : 3);
    const name = tokens[at + 1]?.symbol === '.' ? tokens[at + 2] : tokens[at];
    if (isName(name)) {
      names.set(name.text.toLowerCase(), name.text);
    }
  });
  return [...names.values()];
}

// The index of the last of these words before the cursor that isn't in brackets.
function lastWord({ tokens, cursor }: Statement, words: string[]): number {
  let depth = 0;
  for (let index = cursor - 1; index >= 0; index--) {
    depth += tokens[index].symbol === ')' ? 1 : tokens[index].symbol === '(' ? -1 : 0;
    if (depth <= 0 && words.includes(tokens[index].word)) {
      return index;
    }
  }
  return -1;
}

// null: nothing is offered here (inside a comment or a string, in a number, for a new name).
export function readSqlite(text: string, offset: number): SqliteCursor | null {
  let from = 0;
  if (offset > TEXT_BEFORE_CURSOR) {
    const lineBreak = text.indexOf('\n', offset - TEXT_BEFORE_CURSOR);
    from = lineBreak >= 0 && lineBreak < offset ? lineBreak + 1 : offset - TEXT_BEFORE_CURSOR;
  }
  const before = tokenize(text.slice(0, offset), from);
  const last = before.tokens[before.tokens.length - 1] as SqliteToken | undefined;
  if (before.endsInside || (last?.end === offset && (last.kind === 'number' || last.kind === 'parameter'))) {
    return null;
  }
  const isTyping = last !== undefined && last.end === offset && (last.kind === 'word' || last.isOpen);
  const typed = isTyping ? last.text : '';
  const quote = isTyping && last.kind === 'name' ? (text[last.start] as SqliteQuote) : null;
  const script = isTyping ? before.tokens.slice(0, -1) : before.tokens;
  const restOfName = quote !== null ? lengthAt(REST_OF_QUOTED[quote], text, offset) : typed === '' ? 0 : lengthAt(REST_OF_WORD, text, offset);

  const rest = tokenize(text.slice(0, offset + TEXT_AFTER_CURSOR), offset + restOfName).tokens;
  const statement = statementAt([...script, ...rest], script.length);
  const { tokens, trigger } = statement;
  const verb = verbOf(statement);

  // The names before the dots: a, main.film
  const dotted: string[] = [];
  let nameAt = statement.cursor;
  while (tokens[nameAt - 1]?.symbol === '.') {
    const owner = tokens[nameAt - 2] as SqliteToken | undefined;
    if (owner?.kind !== 'name' && owner?.kind !== 'word') {
      return null;
    }
    dotted.unshift(owner.text);
    nameAt -= 2;
  }

  const introducer = tokens[nameAt - 1] as SqliteToken | undefined;
  let position = positionAfter(tokens, nameAt - 1, verb.word);
  if (position === null) {
    return null;
  }
  if (dotted.length > 0 && (position === 'keyword' || position === 'afterName')) {
    // Whatever it is, the names before the dot say what follows it.
    position = 'expression';
  }

  // FROM main.| : what stands before the dot is a schema or a table still being named, not yet a table of the statement.
  const references = tableReferences(statement).filter(table => dotted.length === 0 || table.at !== nameAt);
  const ctes = cteNames(tokens);
  const temporary = temporaryTables(script);
  const isLocal = (table: SqliteTable) => table.schema === null && [...ctes, ...temporary].some(name => sameName(name, table.name));
  const known = references.filter(table => !isLocal(table));

  // What the statement changes: UPDATE t, INSERT INTO t, DELETE FROM t, ALTER TABLE t; CREATE INDEX i ON t.
  const changed = references.find(table => table.at > verb.at && ['INTO', 'UPDATE', 'TABLE', 'ON'].includes(table.after))
    ?? (verb.word === 'DELETE' ? references.find(table => table.after === 'FROM') : undefined) ?? null;
  const target = changed && !isLocal(changed) ? changed : null;
  const isInsert = verb.word === 'INSERT' || verb.word === 'REPLACE';
  const conflict = isInsert ? lastWord(statement, ['CONFLICT']) : -1;

  let tables: SqliteTable[] = known;
  if (changed && (lastWord(statement, ['RETURNING']) >= 0 || conflict >= 0)) {
    // Only the changed row is left to read.
    tables = target ? [target] : [];
  } else if (isInsert && position === 'expression') {
    // INSERT INTO t SELECT |: only the query's own tables have columns here.
    tables = known.filter(table => table !== changed);
  }

  // The rows with names of their own.
  const rows = [
    ...(trigger?.rows ?? []).map(name => ({ name, detail: name === 'new' ? 'the new row' : 'the old row', table: trigger?.table ?? null })),
    ...(conflict >= 0 ? [{ name: 'excluded', detail: 'the row that is not inserted', table: target }] : []),
  ];
  const isNamed = (name: string) => sameName(name, dotted[0]);
  if (position === 'expression' && dotted.length === 1 && !tables.some(table => isNamed(table.alias ?? table.name))) {
    const row = rows.find(({ name }) => isNamed(name));
    if (row) {
      tables = row.table ? [{ ...row.table, alias: dotted[0] }] : [];
    } else if ([...ctes, ...temporary].some(isNamed) || references.some(table => isLocal(table) && table.alias !== null && isNamed(table.alias))) {
      // Their columns aren't known, and those of a table with that name would be wrong.
      return null;
    }
  }

  let own: SqliteTable | null = target;
  if (position === 'ownColumn') {
    const start = introducer?.symbol === ',' ? listStart(tokens, nameAt - 2) : nameAt - 1;
    const owner = nameStart(tokens, start - 1);
    if (tokens[start]?.word === 'OF') {
      own = trigger?.table ?? null;
    } else if (tokens[start]?.symbol === '(' && tokens[owner - 1]?.word === 'REFERENCES') {
      own = { schema: null, name: tokens[start - 1].text, alias: null };
    }
  }

  // As the keywords: SELECT with NEW, select with new.
  const inTypedCase = (name: string) => typed === '' || startsLow(typed) ? name : name.toUpperCase();
  return {
    position,
    opensOnSpace: introducer !== undefined && nameAt === statement.cursor && position !== 'keyword' && OPENS_ON_SPACE.has(introducer.word),
    dotted: dotted.length > 0 ? dotted : null,
    tables: tables.map(({ schema, name, alias, isCall }) => ({ schema, name, alias, isCall })),
    own: own && { schema: own.schema, name: own.name, alias: null },
    localTables: position === 'relation' || position === 'source'
      ? [...ctes.map(name => ({ name, detail: 'common table expression' })), ...temporary.map(name => ({ name, detail: 'temporary table' }))]
      : [],
    rows: rows.map(({ name, detail }) => ({ name: inTypedCase(name), detail })),
    keywords: dotted.length > 0 || quote !== null ? [] : keywordsFor(position, typed, () => wordsAfterName(tokens, nameAt, references)),
    typesFirst: position === 'keyword' && fitsType(tokens, nameAt),
    typed,
    quote,
    typedLength: isTyping ? offset - last.start : 0,
    restLength: quote === null ? 0 : restOfName,
  };
}

// What fits at the cursor of a T-SQL text. There is no T-SQL parser in the editor's library, so this reads the words around
// the cursor: where its statement starts and ends, the tables that statement names, and the word in front of the cursor.
// It is not a parser and follows no syntax. What it doesn't know: the columns of CTEs, derived tables, temporary tables and
// table variables (it knows their names), which tables belong to which subquery (a statement's tables count everywhere in
// it, as for PostgreSQL), procedure parameters, and CREATE INDEX and CREATE TRIGGER (no columns there).
import {
  BEFORE_INNER_DATA_WORD, comparesValues, cteNames, DATA_WORDS, isName, OBJECT_WORDS, sameName, statementAt, tableReferences,
  type TableReference, type TsqlTable,
} from './tsqlStatement';
import { tokenize, type TsqlToken } from './tsqlTokens';
import { TSQL_KEYWORDS, TSQL_WORDS_AFTER_NAME } from './tsqlWords';

// What can come next. source: a table, view or function to read from. relation: a table or view. insertColumn: a column of
// the INSERT's own table. expression: columns, functions, variables and keywords. keyword: only a keyword. afterName: a
// name or a value just ended, so a keyword or an alias follows.
export type TsqlPosition = 'source' | 'relation' | 'procedure' | 'function' | 'insertColumn' | 'expression' | 'keyword' | 'afterName';

// A name the text itself makes: a CTE, a temporary table, a table variable, or an alias (after UPDATE and DELETE).
export interface TsqlLocalName {
  name: string;
  detail: string;
}

export interface TsqlCursor {
  position: TsqlPosition;
  // A typed space may open the list here: the cursor directly follows a word that introduces a name.
  opensOnSpace: boolean;
  // The names before the dots in front of the cursor; '' for one left out (db..table). null: no dot.
  dotted: string[] | null;
  // The statement's tables. `inserted` and `deleted` stand for the changed table when the cursor follows one of them.
  tables: TsqlTable[];
  // The table an INSERT lists columns of, or an UPDATE, DELETE or MERGE changes.
  target: TsqlTable | null;
  // Offered where a table fits.
  localNames: TsqlLocalName[];
  // The keywords that fit, in the case of what is being typed.
  keywords: string[];
  // The variables of the batch so far, with their @.
  variables: string[];
  // What has been typed of the name, without the quote that opened it.
  typed: string;
  quote: '[' | '"' | null;
  // What a completion replaces: this many characters before the cursor (from the quote on), and after it the rest of a
  // quoted name.
  typedLength: number;
  restLength: number;
}

// How much text around the cursor is read, so a script of many megabytes doesn't hold up typing (300,000 characters take
// about 20 ms). Reading then starts at a line in the middle, which is wrong if that line is inside a string or a comment.
const TEXT_BEFORE_CURSOR = 300_000;
const TEXT_AFTER_CURSOR = 20_000;

const LIST_WORDS: ReadonlySet<string> = new Set([
  'SELECT', 'FROM', 'WHERE', 'BY', 'SET', 'HAVING', 'VALUES', 'OUTPUT', 'DECLARE', 'ADD', 'TABLE', 'VIEW', 'PROC',
  'PROCEDURE', 'FUNCTION', 'EXEC', 'EXECUTE',
]);

// Whether the word at the index can open a list, such as SELECT a, b.
function opensList(tokens: TsqlToken[], index: number): boolean {
  const next = tokens[index + 1] as TsqlToken | undefined;
  switch (tokens[index].word) {
    case 'WITH':
      // A table hint
      return next?.symbol !== '(';
    case 'ON':
      // ON DELETE CASCADE
      return next?.word !== 'DELETE' && next?.word !== 'UPDATE';
    default:
      return LIST_WORDS.has(tokens[index].word);
  }
}

// Walks back from the index over balanced parentheses to the word that opened the list the cursor is in, or to an open (.
function listStart(tokens: TsqlToken[], from: number): number {
  let depth = 0;
  for (let index = from; index >= 0; index--) {
    const { symbol } = tokens[index];
    if (symbol === ')') {
      depth++;
    } else if (symbol === '(') {
      if (depth === 0) {
        return index;
      }
      depth--;
    } else if (depth === 0 && opensList(tokens, index)) {
      return index;
    }
  }
  return -1;
}

// The index of the first part of the name that ends at the index: of dbo.film, dbo's.
function nameStart(tokens: TsqlToken[], end: number): number {
  let start = end;
  while (start >= 2 && tokens[start - 1].symbol === '.' && isName(tokens[start - 2])) {
    start -= 2;
  }
  return start;
}

// After these a keyword comes next, not a name. The rest of the reserved words are followed by an expression.
const BEFORE_KEYWORD: ReadonlySet<string> = new Set([
  'ASC', 'BEGIN', 'CROSS', 'CURRENT_TIMESTAMP', 'DEFAULT', 'DESC', 'FULL', 'GROUP', 'INNER', 'IS', 'LEFT', 'ORDER', 'OUTER',
  'RIGHT', 'UNION', 'MATCHED', 'PARTITION', 'TRY', 'CATCH',
]);

// Whether the token ends TOP 10 or TOP (10): what follows is what follows SELECT.
function endsTop(tokens: TsqlToken[], index: number): boolean {
  const start = tokens[index]?.symbol === ')' ? listStart(tokens, index - 1) : index;
  return (tokens[start]?.kind === 'number' || tokens[start]?.symbol === '(') && tokens[start - 1]?.word === 'TOP';
}

// What can follow the token at the index; null when nothing the list knows does (a new name, for example).
function positionAfter(tokens: TsqlToken[], index: number, verb: string): TsqlPosition | null {
  const token = tokens[index] as TsqlToken | undefined;
  const before = tokens[index - 1] as TsqlToken | undefined;
  if (!token) {
    return 'keyword';
  }
  if (endsTop(tokens, index)) {
    return 'expression';
  }
  // In a declaration a type follows the name, not an alias.
  const afterName = ['DECLARE', 'CREATE', 'ALTER'].includes(verb) ? 'keyword' : 'afterName';
  if (token.kind === 'name' || token.kind === 'string' || token.kind === 'number') {
    return afterName;
  }

  if (token.kind === 'symbol') {
    switch (token.symbol) {
      case ')':
        return afterName;
      case ';':
        return 'keyword';
      case '*':
        // All columns, or a multiplication.
        return before && (['SELECT', 'DISTINCT'].includes(before.word) || [',', '(', '.'].includes(before.symbol) || endsTop(tokens, index - 1))
          ? 'afterName' : 'expression';
      case ',': {
        const start = listStart(tokens, index - 1);
        const word = tokens[start]?.word;
        // A CTE's new name; a procedure's next argument. Otherwise the same as after the list's first word.
        return word === 'WITH' ? null : word === 'EXEC' || word === 'EXECUTE' || start < 0 ? 'expression' : positionAfter(tokens, start, verb);
      }
      case '(': {
        if (before?.word === 'INSERT') {
          // MERGE's INSERT ( … )
          return 'insertColumn';
        }
        const word = before?.word === 'TABLE' ? 'TABLE' : isName(before) ? tokens[nameStart(tokens, index - 1) - 1]?.word : '';
        // INSERT INTO t ( … ); CREATE TABLE t ( … ) and @t TABLE ( … ) name new columns.
        return word === 'INTO' || word === 'INSERT' ? 'insertColumn' : word === 'TABLE' ? null : 'expression';
      }
      case '=': {
        // EXEC @result = procedure
        const opener = tokens[index - 2] as TsqlToken | undefined;
        return opener?.word === 'EXEC' || opener?.word === 'EXECUTE' ? 'procedure' : 'expression';
      }
      default:
        return 'expression';
    }
  }

  const { word } = token;
  switch (word) {
    case 'FROM':
      return comparesValues(tokens, index) ? 'expression' : 'source';
    case 'JOIN': case 'APPLY': case 'USING':
      return 'source';
    case 'INTO': case 'REFERENCES':
      return 'relation';
    case 'INSERT': case 'UPDATE': case 'DELETE': case 'MERGE':
      return before && BEFORE_INNER_DATA_WORD.has(before.word) ? 'keyword' : 'relation';
    case 'EXEC': case 'EXECUTE':
      return 'procedure';
    case 'EXISTS': {
      // DROP TABLE IF EXISTS t
      const kind = before?.word === 'IF' ? index - 2 : -1;
      return kind >= 0 && OBJECT_WORDS.has(tokens[kind].word) ? positionAfter(tokens, kind, verb) : 'expression';
    }
    case 'SET':
      return verb === 'UPDATE' || verb === 'MERGE' ? 'expression' : 'keyword';
    case 'AS':
      // A new alias, except in CAST(x AS type), CREATE … AS, DECLARE @x AS type.
      return ['CREATE', 'ALTER', 'DECLARE'].includes(verb) || ['CAST', 'TRY_CAST'].includes(tokens[listOpener(tokens, index)]?.word)
        ? 'keyword' : null;
    case 'WITH':
      // WITH name AS (…) starts a statement; elsewhere hints and options follow.
      return before ? 'expression' : null;
    case 'DECLARE': case 'USE': case 'GOTO':
      return null;
    case 'ADD':
      // ALTER TABLE t ADD: a new column's name
      return null;
    case 'END':
      // Of CASE … END, a value, unless it ends a BEGIN.
      return verb === 'END' ? 'keyword' : afterName;
    case 'NULL':
      return afterName;
  }
  if (OBJECT_WORDS.has(word)) {
    if (before?.word === 'CREATE') {
      return null;
    }
    if (!before || !['ALTER', 'DROP', 'TRUNCATE'].includes(before.word)) {
      // DECLARE @t TABLE, RETURNS TABLE
      return 'keyword';
    }
    return word === 'TABLE' || word === 'VIEW' ? 'relation' : word === 'FUNCTION' ? 'function' : word.startsWith('PROC') ? 'procedure' : 'keyword';
  }
  return isName(token) ? afterName : BEFORE_KEYWORD.has(word) ? 'keyword' : 'expression';
}

// The index of the word before the ( the index is in: of CAST(x AS …), CAST's.
function listOpener(tokens: TsqlToken[], index: number): number {
  const start = listStart(tokens, index);
  return tokens[start]?.symbol === '(' ? start - 1 : -1;
}

// After one of these words and a space, the list opens by itself. Not after INSERT and DELETE: INTO and FROM come next.
const OPENS_ON_SPACE: ReadonlySet<string> = new Set([
  'FROM', 'JOIN', 'APPLY', 'USING', 'INTO', 'UPDATE', 'TABLE', 'VIEW', 'EXEC', 'EXECUTE', 'PROC', 'PROCEDURE', 'FUNCTION',
  'REFERENCES', 'SELECT', 'WHERE', 'AND', 'OR', 'ON', 'BY', 'SET', 'HAVING',
]);

const REST_OF_WORD = /[\p{L}\p{M}\p{N}_@#$]*/uy;
// The rest of a quoted name the cursor is in, up to its closing quote. Not over characters that say it is something else.
const REST_OF_BRACKET_NAME = /[^[\]\r\n'(),;=]*\]/y;
const REST_OF_QUOTED_NAME = /[^"\r\n'(),;=]*"/y;

function lengthAt(pattern: RegExp, text: string, position: number): number {
  pattern.lastIndex = position;
  return pattern.exec(text)?.[0].length ?? 0;
}

// Keeps the first of the names that differ only in case.
function distinct(names: string[]): string[] {
  const seen = new Set<string>();
  return names.filter(name => !seen.has(name.toLowerCase()) && !!seen.add(name.toLowerCase()));
}

// The keywords that fit, in lower case when the typed word is: then Enter after a whole word (end, begin) finds nothing to
// change and makes a line break (acceptSuggestionOnEnter in DatabaseCommand.tsx). After a name only those that begin with at
// least two typed letters: most aliases are shorter, and the list would turn f and Enter into FOR.
function keywordsFor(position: TsqlPosition, introducer: string, typed: string): string[] {
  let words: readonly string[] = [];
  if (position === 'afterName') {
    words = typed.length < 2 && typed !== '' ? [] : TSQL_WORDS_AFTER_NAME.filter(word => word.startsWith(typed.toUpperCase()));
  } else if (position === 'expression' || position === 'keyword' || (position === 'relation' && DATA_WORDS.has(introducer))) {
    // After INSERT, INTO may follow, after DELETE, FROM; after FROM only a name.
    words = TSQL_KEYWORDS;
  }
  return /^\p{Ll}/u.test(typed) ? words.map(word => word.toLowerCase()) : [...words];
}

// null: nothing is offered here (inside a comment or a string, in a number, for a new name, after GO).
export function readTsql(text: string, offset: number): TsqlCursor | null {
  let from = 0;
  if (offset > TEXT_BEFORE_CURSOR) {
    const lineBreak = text.indexOf('\n', offset - TEXT_BEFORE_CURSOR);
    from = lineBreak >= 0 && lineBreak < offset ? lineBreak + 1 : offset - TEXT_BEFORE_CURSOR;
  }
  const before = tokenize(text.slice(0, offset), from);
  if (before.endsInside) {
    return null;
  }
  const { tokens } = before;

  const last = tokens[tokens.length - 1] as TsqlToken | undefined;
  const isTyping = last !== undefined && last.end === offset && (last.kind === 'word' || last.isOpen);
  if (last?.end === offset && (last.kind === 'number' || last.kind === 'go' || last.text.startsWith('@@'))) {
    // Enter after GO makes a line break and doesn't insert a column such as goal.
    return null;
  }
  const typed = isTyping ? last.text : '';
  const quote = isTyping && last.kind === 'name' ? (text[last.start] as '[' | '"') : null;
  if (isTyping) {
    tokens.pop();
  }
  const restOfName = quote === null
    ? (typed === '' ? 0 : lengthAt(REST_OF_WORD, text, offset))
    : lengthAt(quote === '[' ? REST_OF_BRACKET_NAME : REST_OF_QUOTED_NAME, text, offset);

  let batchStart = tokens.length;
  while (batchStart > 0 && tokens[batchStart - 1].kind !== 'go') {
    batchStart--;
  }
  const batch = tokens.slice(batchStart);
  const rest = tokenize(text.slice(0, offset + TEXT_AFTER_CURSOR), offset + restOfName).tokens;
  const nextGo = rest.findIndex(token => token.kind === 'go');
  const statement = statementAt([...batch, ...(nextGo < 0 ? rest : rest.slice(0, nextGo))], batch.length);

  // The names before the dots: a, dbo.film, sakila..film
  const dotted: string[] = [];
  let nameAt = statement.cursor;
  while (statement.tokens[nameAt - 1]?.symbol === '.') {
    const owner = statement.tokens[nameAt - 2] as TsqlToken | undefined;
    if (owner?.symbol === '.') {
      dotted.unshift('');
      nameAt--;
    } else if (owner && (owner.kind === 'name' || owner.kind === 'word') && !owner.text.startsWith('@')) {
      dotted.unshift(owner.text);
      nameAt -= 2;
    } else {
      return null;
    }
  }

  const introducer = statement.tokens[nameAt - 1] as TsqlToken | undefined;
  let position = positionAfter(statement.tokens, nameAt - 1, statement.verb);
  if (position === null) {
    return null;
  }
  if (dotted.length > 0 && (position === 'keyword' || position === 'afterName')) {
    // Whatever it is, the names before the dot say what follows it.
    position = 'expression';
  }

  // FROM sales.| : what stands before the dot is a schema or a table still being named, not yet a table of the statement.
  const references = tableReferences(statement).filter(table => dotted.length === 0 || table.at !== nameAt);
  const ctes = cteNames(statement.tokens);
  const isAlias = (table: TableReference) => table.schema === null && references.some(other => other !== table && other.alias !== null && sameName(other.alias, table.name));
  const isCte = (table: TableReference) => table.schema === null && ctes.some(name => sameName(name, table.name));
  let tables = references.filter(table => !(isAlias(table) && table.alias === null) && !isCte(table));

  const isNamed = (name: string) => sameName(name, dotted[0]);
  if (position === 'expression' && dotted.length === 1 && !tables.some(table => isNamed(table.alias ?? table.name))
    && (ctes.some(isNamed) || references.some(table => isCte(table) && table.alias !== null && isNamed(table.alias)))) {
    // A CTE's columns aren't known, and those of a table with its name would be wrong.
    return null;
  }

  // What the statement changes: UPDATE t, INSERT INTO t, DELETE FROM t, MERGE INTO t; or the table whose alias stands there.
  const changed = references.find(table => table.at > statement.verbAt
    && (table.after === statement.verb || (table.after === 'INTO' && (statement.verb === 'INSERT' || statement.verb === 'MERGE'))
      || (table.after === 'FROM' && statement.verb === 'DELETE'))) ?? null;
  const target = changed && isAlias(changed) ? tables.find(table => table.alias !== null && sameName(table.alias, changed.name)) ?? null : changed;
  if (statement.verb === 'INSERT' && position === 'expression') {
    // INSERT INTO t SELECT |: only the query's own tables have columns here.
    tables = tables.filter(table => table !== changed);
  }
  if (target && dotted.length === 1 && (sameName(dotted[0], 'inserted') || sameName(dotted[0], 'deleted'))) {
    // OUTPUT inserted.x: the columns of the changed table.
    tables = [{ ...target, alias: dotted[0] }, ...tables];
  }

  const localNames: TsqlLocalName[] = [];
  if (position === 'relation' || position === 'source') {
    if (introducer?.word === 'UPDATE' || introducer?.word === 'DELETE') {
      localNames.push(...tables.filter(table => table.alias !== null).map(table => ({ name: table.alias ?? '', detail: `alias of ${table.name}` })));
    }
    localNames.push(
      ...ctes.map(name => ({ name, detail: 'common table expression' })),
      ...distinct(batch.filter((token, index) => token.word.startsWith('@')
        && (batch[index + 1]?.word === 'TABLE' || (batch[index + 1]?.word === 'AS' && batch[index + 2]?.word === 'TABLE'))).map(token => token.text))
        .map(name => ({ name, detail: 'table variable' })),
      // Temporary tables outlive the batch.
      ...distinct(tokens.filter(token => token.word.startsWith('#')).map(token => token.text)).map(name => ({ name, detail: 'temporary table' })),
    );
  }

  return {
    position,
    opensOnSpace: introducer !== undefined && nameAt === statement.cursor && OPENS_ON_SPACE.has(introducer.word),
    dotted: dotted.length > 0 ? dotted : null,
    tables: tables.map(({ database, schema, name, alias }) => ({ database, schema, name, alias })),
    target: target && { database: target.database, schema: target.schema, name: target.name, alias: target.alias },
    localNames,
    keywords: dotted.length > 0 || quote !== null ? [] : keywordsFor(position, introducer?.word ?? '', typed),
    variables: distinct(batch.filter(token => token.word.startsWith('@') && !token.word.startsWith('@@')).map(token => token.text)),
    typed,
    quote,
    typedLength: isTyping ? offset - last.start : 0,
    restLength: quote === null ? 0 : restOfName,
  };
}

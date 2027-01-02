// Where an Oracle statement starts and ends, the block of PL/SQL it stands in, and the tables it names, read from its words
// (oracleTokens.ts).
import { afterParentheses, comparesValues } from '../tokens';
import { isUnit, nameOf, type OracleToken } from './oracleTokens';
import { ORACLE_RESERVED_WORDS, ORACLE_WORDS } from './oracleWords';

export interface OracleTable {
  schema: string | null;
  // As the server keeps it: FILM for film.
  name: string;
  alias: string | null;
  // What the text calls it, alias or name, as it is written there: f, "My f".
  written: string;
}

// sql: outside PL/SQL. header: from PROCEDURE, TRIGGER, … to its IS. declaration: up to BEGIN. body: behind it.
export type OracleSection = 'sql' | 'header' | 'declaration' | 'body';

export interface Statement {
  tokens: OracleToken[];
  // The index of the first token after the cursor; the token before it is what the cursor follows.
  cursor: number;
  section: OracleSection;
  // The table of the trigger that this statement makes or belongs to. null: not written yet. undefined: no trigger.
  trigger?: OracleTable | null;
  // The variables, parameters and cursors that the text declares before the cursor in the blocks around it, as they are written.
  variables: string[];
  // The statement is a cursor's query: CURSOR c IS |
  isQuery?: boolean;
}

const RESERVED: ReadonlySet<string> = new Set(ORACLE_RESERVED_WORDS);
const WORDS: ReadonlySet<string> = new Set(ORACLE_WORDS);

export function isName(token: OracleToken | undefined): token is OracleToken {
  return token !== undefined && (token.kind === 'name' || (token.kind === 'word' && !RESERVED.has(token.word)));
}

// An alias without AS: from film left join … has none.
const isBareAlias = (token: OracleToken | undefined) => isName(token) && !WORDS.has(token.word);

const written = (token: OracleToken) => token.kind === 'name' ? `"${token.text}"` : token.text;

// The name at the index, with its schema, and the index after it. Not over the cursor: what follows it is not yet part of the name.
function nameAt(tokens: OracleToken[], index: number, cursor: number): { table: OracleTable; next: number } | null {
  const first = tokens[index] as OracleToken | undefined;
  if (!isName(first) || index === cursor) {
    return null;
  }
  const second = tokens[index + 2] as OracleToken | undefined;
  return tokens[index + 1]?.symbol === '.' && index + 1 !== cursor && index + 2 !== cursor && isName(second)
    ? { table: { schema: nameOf(first), name: nameOf(second), alias: null, written: written(second) }, next: index + 3 }
    : { table: { schema: null, name: nameOf(first), alias: null, written: written(first) }, next: index + 1 };
}

interface Block {
  section: 'declaration' | 'body';
  variables: string[];
}

// The first words of a declaration that isn't a variable's.
const DECLARING: ReadonlySet<string> = new Set(['BEGIN', 'CURSOR', 'END', 'FUNCTION', 'PRAGMA', 'PROCEDURE', 'SUBTYPE', 'TYPE']);

// The statement around the cursor. A semicolon ends one, and so do a line with only a slash and the end of a line of SQL*Plus. In a block each
// of its statements counts for itself, also behind THEN, ELSE and LOOP, so that its tables are its own.
export function statementAt(tokens: OracleToken[], cursor: number): Statement {
  let start = 0;
  let blocks: Block[] = [];
  let trigger: OracleTable | null | undefined;
  // The kind of the object whose header is being read.
  let header = '';
  let parameters: string[] = [];
  let depth = 0;
  let openCases = 0;
  let isQuery = false;

  let end = 0;
  for (; end < tokens.length; end++) {
    const { kind, word, symbol } = tokens[end];
    const before = end > start ? tokens[end - 1] : undefined;
    const block = blocks[blocks.length - 1] as Block | undefined;
    const isFirst = end === start;
    // Where the next statement starts; -1: not here.
    let next = -1;

    if (kind === 'end' || symbol === ';') {
      next = end + 1;
    } else if (header !== '' && depth === 0 && ((word === 'IS' || word === 'AS') || (header === 'TRIGGER' && (word === 'DECLARE' || word === 'BEGIN')))) {
      // CREATE TYPE t AS OBJECT (…) has no block; a type's body has.
      next = header === 'TYPE' ? -1 : end + 1;
    } else if (header === 'TRIGGER' && word === 'COMPOUND' && tokens[end + 1]?.word === 'TRIGGER') {
      // Its sections stand in a block of their own.
      next = end + 2;
    } else if (isFirst && ['DECLARE', 'BEGIN', 'EXCEPTION', 'ELSE', 'LOOP'].includes(word) && (word !== 'EXCEPTION' || block?.section === 'body')) {
      next = end + 1;
    } else if (isFirst && symbol === '<' && tokens[end + 1]?.symbol === '<') {
      // <<label>>
      next = tokens[end + 3]?.symbol === '>' && tokens[end + 4]?.symbol === '>' ? end + 5 : -1;
    } else if (block?.section === 'body' && depth === 0 && openCases === 0 && before?.word !== 'END' && tokens[start].word !== 'MERGE'
      && ['THEN', 'ELSE', 'LOOP'].includes(word)) {
      next = end + 1;
    } else if (block?.section === 'declaration' && depth === 0 && word === 'IS' && tokens[start].word === 'CURSOR') {
      next = end + 1;
    }

    if (next >= 0) {
      if (end >= cursor) {
        break;
      }
      if (kind === 'end') {
        blocks = [];
        trigger = undefined;
      } else if (word === 'BEGIN' && block?.section === 'declaration') {
        block.section = 'body';
      } else if (word === 'BEGIN' || word === 'DECLARE' || header !== '' && (word === 'IS' || word === 'AS' || word === 'COMPOUND')) {
        blocks.push({ section: word === 'BEGIN' ? 'body' : 'declaration', variables: parameters });
        parameters = [];
      }
      if (symbol === ';' || kind === 'end' || header !== '') {
        header = '';
        parameters = [];
      }
      if (symbol === ';' && blocks.length === 0) {
        trigger = undefined;
      }
      isQuery = word === 'IS' && tokens[start].word === 'CURSOR' && block?.section === 'declaration';
      start = next;
      end = next - 1;
      depth = 0;
      openCases = 0;
      continue;
    }

    if (isFirst && end < cursor) {
      const following = tokens[end + 1] as OracleToken | undefined;
      if (word === 'END' && !['IF', 'LOOP', 'CASE'].includes(following?.word ?? '')) {
        blocks.pop();
      } else if (block?.section === 'declaration' && (word === 'PROCEDURE' || word === 'FUNCTION')) {
        header = word;
      } else if (block?.section === 'declaration' && trigger && ['BEFORE', 'AFTER', 'INSTEAD'].includes(word)) {
        // BEFORE EACH ROW IS, of a compound trigger.
        header = 'TIMING';
      } else if (block?.section === 'declaration' && isName(tokens[end]) && !DECLARING.has(word)) {
        block.variables.push(written(tokens[end]));
      } else if (block && (word === 'CURSOR' || word === 'FOR' || word === 'FORALL') && isName(following) && end + 1 < cursor) {
        block.variables.push(written(following));
      }
    }
    if (header === '' && isUnit(tokens, end, word)) {
      header = word;
      trigger = word === 'TRIGGER' ? null : undefined;
    } else if (header === 'TYPE' && word === 'BODY') {
      header = 'TYPE BODY';
    } else if (header === 'TRIGGER' && word === 'ON' && depth === 0) {
      trigger = nameAt(tokens, end + 1, cursor)?.table ?? null;
    } else if (header !== '' && header !== 'TRIGGER' && depth === 1 && end < cursor && isName(tokens[end]) && (before?.symbol === '(' || before?.symbol === ',')) {
      // Not of a trigger, whose brackets are its WHEN (new.title IS NULL).
      parameters.push(written(tokens[end]));
    }
    depth += symbol === '(' ? 1 : symbol === ')' ? -1 : 0;
    // CASE at a statement's start is PL/SQL's own, whose THEN begins a statement.
    if (word === 'CASE' && before?.word !== 'END' && !(isFirst && block)) {
      openCases++;
    } else if (word === 'END' && openCases > 0) {
      openCases--;
    }
  }

  return {
    tokens: tokens.slice(start, end),
    cursor: cursor - start,
    section: header !== '' ? 'header' : blocks[blocks.length - 1]?.section ?? 'sql',
    trigger,
    isQuery,
    // "v" is another name than v, which is V.
    variables: [...new Map([...blocks.flatMap(block => block.variables), ...parameters]
      .map(name => [name.startsWith('"') ? name.slice(1, -1) : name.toUpperCase(), name])).values()],
  };
}

// A name the text itself makes, as the server compares it and as it is written there.
export type OracleLocalName = Pick<OracleTable, 'name' | 'written'>;

// The CTEs of WITH a AS (…), b (x, y) AS (…) at the index, and the index of what follows them.
function readCtes(tokens: OracleToken[], at: number): { names: OracleLocalName[]; next: number } {
  const names: OracleLocalName[] = [];
  let next = at;
  if (tokens[next]?.word !== 'WITH' || tokens[next - 1]?.word === 'START') {
    return { names, next };
  }
  next++;
  while (isName(tokens[next])) {
    names.push({ name: nameOf(tokens[next]), written: written(tokens[next]) });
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
  return { names, next };
}

export function cteNames(tokens: OracleToken[]): OracleLocalName[] {
  return tokens.flatMap((token, index) => token.word === 'WITH' ? readCtes(tokens, index).names : []);
}

const DATA_WORDS: ReadonlySet<string> = new Set(['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'MERGE']);

// The word that says what the statement does: its first, the one after WITH … AS (…), of CREATE VIEW v AS SELECT … the SELECT once the cursor is
// behind it, and of FORALL i IN 1..n UPDATE … the UPDATE.
export function verbOf({ tokens, cursor }: Statement): { word: string; at: number } {
  let at = 0;
  const first = tokens[0]?.word;
  if (first === 'CREATE' || first === 'FORALL' || first === 'OPEN' || first === 'EXPLAIN') {
    let depth = 0;
    const inner = tokens.findIndex((token, index) => {
      depth += token.symbol === '(' ? 1 : token.symbol === ')' ? -1 : 0;
      return depth === 0 && index > 0 && (first === 'CREATE' ? tokens[index - 1].word === 'AS' : DATA_WORDS.has(token.word) || token.word === 'WITH');
    });
    at = inner >= 0 && inner < cursor ? inner : first === 'CREATE' && tokens[cursor - 1]?.word === 'AS' ? cursor : 0;
  }
  const { next } = readCtes(tokens, at);
  return { word: next < cursor ? tokens[next]?.word ?? '' : '', at: next };
}

export interface TableReference extends OracleTable {
  // The word before it: FROM (also for a list's further tables), JOIN, UPDATE, …
  after: string;
  // The index of its name, and the one after it and its alias.
  at: number;
  end: number;
}

// The words that end a list of tables.
const AFTER_FROM: ReadonlySet<string> = new Set([
  'SELECT', 'SET', 'WHERE', 'GROUP', 'HAVING', 'ORDER', 'UNION', 'EXCEPT', 'MINUS', 'INTERSECT', 'RETURNING', 'VALUES', 'CONNECT', 'START', 'FETCH',
  'OFFSET', 'PIVOT', 'UNPIVOT',
]);

const STARTS_QUERY: ReadonlySet<string> = new Set(['SELECT', 'WITH']);

// EXTRACT(YEAR FROM d), TRIM(BOTH ' ' FROM t): a value follows, not a table.
const TAKES_FROM: ReadonlySet<string> = new Set(['EXTRACT', 'TRIM']);

// Whether a value follows the FROM at the index. open: the index of the ( it is in; -1: none.
export function isValueFrom(tokens: OracleToken[], index: number, open: number): boolean {
  return comparesValues(tokens, index) || (open > 0 && TAKES_FROM.has(tokens[open - 1].word));
}

// The tables the statement names, with their aliases.
export function tableReferences(statement: Statement): TableReference[] {
  const { tokens, cursor, section } = statement;
  const references: TableReference[] = [];
  if (section === 'header') {
    return references;
  }
  const verb = verbOf(statement);
  const first = tokens[0]?.word;
  const isIndex = first === 'CREATE' && tokens.slice(1, 4).some(token => token.word === 'INDEX');
  // INSERT ALL INTO a … INTO b … SELECT …
  const isMultiInsert = verb.word === 'INSERT' && ['ALL', 'FIRST'].includes(tokens[verb.at + 1]?.word);
  let isQueried = false;
  // For each open bracket: its index, and whether its text is in a list of tables, where a comma brings the next one.
  const open = [{ at: -1, inFrom: false }];
  for (let index = 0; index < tokens.length; index++) {
    const { word, symbol } = tokens[index];
    const before = tokens[index - 1] as OracleToken | undefined;
    const inside = open[open.length - 1];
    const isListed = inside.inFrom;
    isQueried ||= word === 'SELECT';
    // FROM (film f JOIN actor a ON …): brackets around tables, not around a query or a function's values.
    const isJoined = symbol === '(' && !STARTS_QUERY.has(tokens[index + 1]?.word)
      && (before?.word === 'JOIN' || (before?.word === 'FROM' && !isValueFrom(tokens, index - 1, inside.at)) || (isListed && [',', '('].includes(before?.symbol ?? '')));
    if (symbol === '(') {
      open.push({ at: index, inFrom: isJoined });
      if (!isJoined) {
        continue;
      }
    }
    if (symbol === ')') {
      if (open.length > 1) {
        open.pop();
      }
      continue;
    }
    const isFrom = word === 'FROM' && !isValueFrom(tokens, index, inside.at);
    if (isFrom || AFTER_FROM.has(word)) {
      inside.inFrom = isFrom;
    }

    const isList = isFrom || word === 'JOIN' || isJoined || (symbol === ',' && isListed) || (word === 'USING' && verb.word === 'MERGE');
    const isChange = (word === 'INTO' && (before?.word === 'INSERT' || before?.word === 'MERGE' || (isMultiInsert && !isQueried)))
      || (index === verb.at && (word === 'UPDATE' || word === 'DELETE'));
    const isNamed = (word === 'TABLE' && first !== 'CREATE') || (word === 'ON' && isIndex);
    if (!isList && !isChange && !isNamed) {
      continue;
    }
    // Not a query in brackets, whose own tables are found on the way through it and whose columns aren't known.
    const named = nameAt(tokens, index + 1, cursor);
    if (!named) {
      continue;
    }
    const { table } = named;
    let { next } = named;
    if (tokens[next]?.symbol === '(' && isList) {
      // A table function, whose columns aren't known.
      continue;
    }
    if (tokens[next]?.symbol === '@') {
      // Of another database: film@link.
      continue;
    }
    if (['PARTITION', 'SUBPARTITION'].includes(tokens[next]?.word) && tokens[next + 1]?.symbol === '(') {
      next = afterParentheses(tokens, next + 1);
    }
    // The cursor may stand between the name and the next word, which then isn't its alias.
    const aliasAt = isNamed || next === cursor ? -1 : tokens[next]?.word === 'AS' ? next + 1 : isBareAlias(tokens[next]) ? next : -1;
    const alias = aliasAt >= 0 && aliasAt !== cursor && isName(tokens[aliasAt]) ? tokens[aliasAt] : null;
    references.push({
      ...table,
      alias: alias && nameOf(alias),
      written: alias === null ? table.written : written(alias),
      after: word === '' ? 'FROM' : word,
      at: index + 1,
      end: alias === null ? next : aliasAt + 1,
    });
  }
  return references;
}

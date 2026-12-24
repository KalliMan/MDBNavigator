// The tables a statement names, read from its text with patterns. It is the fallback of the database types whose editor has a parser, for
// text the parser can't read yet: PostgreSQL (statementTables.ts) and MySQL (mysql/mysqlText.ts). The way through the statement is here;
// each type gives its own patterns and words.
import type { StatementTable } from './statementTables';

export interface TableScan {
  // The words after which a table is named, with what may stand between them and the name. Global; its first group is the word.
  keyword: RegExp;
  // The three below are sticky. A table reference: name or schema.name, each in a group.
  reference: RegExp;
  // An alias right after a table's name, in the first group: `as x`, or a plain x.
  aliasWithAs: RegExp;
  aliasWithoutAs: RegExp;
  // A name as written, to find each part of a dotted one. Global.
  part: RegExp;
  unquote: (name: string) => string;
  // Whether what follows a table's name, as written, can be its alias: not a word that stands there for another reason.
  canBeAlias: (written: string) => boolean;
  // Whether what follows one of the keywords, as written, can be a table's name.
  canBeTable: (written: string) => boolean;
}

const COMMA = /\s*,\s*/y;

// An alias right after the table name at `position`: `as x`, `as "X"` or a plain word that is not a clause word.
function aliasAt(statement: string, position: number, scan: TableScan): { alias: string; length: number } | null {
  scan.aliasWithAs.lastIndex = position;
  const withAs = scan.aliasWithAs.exec(statement);
  if (withAs) {
    return { alias: scan.unquote(withAs[1]), length: withAs[0].length };
  }
  scan.aliasWithoutAs.lastIndex = position;
  const without = scan.aliasWithoutAs.exec(statement);
  if (without && scan.canBeAlias(without[1])) {
    return { alias: scan.unquote(without[1]), length: without[0].length };
  }
  return null;
}

// The names after the keywords, with an alias when one follows. Comma-separated lists after `from` and `using` (`from a x, b y`) are
// followed too.
export function scanTables(statement: string, scan: TableScan): StatementTable[] {
  const tables: StatementTable[] = [];
  scan.keyword.lastIndex = 0;
  let keyword: RegExpExecArray | null;
  while ((keyword = scan.keyword.exec(statement)) !== null) {
    let position = keyword.index + keyword[0].length;
    for (;;) {
      scan.reference.lastIndex = position;
      const reference = scan.reference.exec(statement);
      if (!reference || !scan.canBeTable(reference[1])) {
        break;
      }
      const [whole, first, second] = reference;
      position += whole.length;
      const alias = aliasAt(statement, position, scan);
      if (alias) {
        position += alias.length;
      }
      tables.push(second
        ? { schema: scan.unquote(first), name: scan.unquote(second), alias: alias?.alias ?? null }
        : { schema: null, name: scan.unquote(first), alias: alias?.alias ?? null });
      if (!['from', 'using'].includes(keyword[1].toLowerCase())) {
        break;
      }
      COMMA.lastIndex = position;
      const comma = COMMA.exec(statement);
      if (!comma) {
        break;
      }
      position += comma[0].length;
    }
  }
  return tables;
}

// The table that a name as written means (`actor`, `public.actor`), with the alias beside it. Only the last two parts count.
export function tableOf(text: string, alias: string | null, { part, unquote }: TableScan): StatementTable | null {
  const parts = (text.match(part) ?? []).map(written => unquote(written));
  if (parts.length === 0) {
    return null;
  }
  return {
    schema: parts.length > 1 ? parts[parts.length - 2] : null,
    name: parts[parts.length - 1],
    alias: alias === null || alias === '' ? null : unquote(alias),
  };
}

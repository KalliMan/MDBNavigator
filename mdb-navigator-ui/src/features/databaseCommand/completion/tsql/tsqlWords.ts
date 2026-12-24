// SQL Server's reserved words (its documentation, "Reserved Keywords (Transact-SQL)"): a name equal to one of them must be
// quoted, in any case. And GO, which ends the batch when it stands alone on a line.
const RESERVED_WORDS = [
  'ADD', 'ALL', 'ALTER', 'AND', 'ANY', 'AS', 'ASC', 'AUTHORIZATION', 'BACKUP', 'BEGIN', 'BETWEEN', 'BREAK', 'BROWSE',
  'BULK', 'BY', 'CASCADE', 'CASE', 'CHECK', 'CHECKPOINT', 'CLOSE', 'CLUSTERED', 'COALESCE', 'COLLATE', 'COLUMN', 'COMMIT',
  'COMPUTE', 'CONSTRAINT', 'CONTAINS', 'CONTAINSTABLE', 'CONTINUE', 'CONVERT', 'CREATE', 'CROSS', 'CURRENT',
  'CURRENT_DATE', 'CURRENT_TIME', 'CURRENT_TIMESTAMP', 'CURRENT_USER', 'CURSOR', 'DATABASE', 'DBCC', 'DEALLOCATE',
  'DECLARE', 'DEFAULT', 'DELETE', 'DENY', 'DESC', 'DISK', 'DISTINCT', 'DISTRIBUTED', 'DOUBLE', 'DROP', 'DUMP', 'ELSE',
  'END', 'ERRLVL', 'ESCAPE', 'EXCEPT', 'EXEC', 'EXECUTE', 'EXISTS', 'EXIT', 'EXTERNAL', 'FETCH', 'FILE', 'FILLFACTOR',
  'FOR', 'FOREIGN', 'FREETEXT', 'FREETEXTTABLE', 'FROM', 'FULL', 'FUNCTION', 'GO', 'GOTO', 'GRANT', 'GROUP', 'HAVING',
  'HOLDLOCK', 'IDENTITY', 'IDENTITY_INSERT', 'IDENTITYCOL', 'IF', 'IN', 'INDEX', 'INNER', 'INSERT', 'INTERSECT', 'INTO',
  'IS', 'JOIN', 'KEY', 'KILL', 'LEFT', 'LIKE', 'LINENO', 'LOAD', 'MERGE', 'NATIONAL', 'NOCHECK', 'NONCLUSTERED', 'NOT',
  'NULL', 'NULLIF', 'OF', 'OFF', 'OFFSETS', 'ON', 'OPEN', 'OPENDATASOURCE', 'OPENQUERY', 'OPENROWSET', 'OPENXML',
  'OPTION', 'OR', 'ORDER', 'OUTER', 'OVER', 'PERCENT', 'PIVOT', 'PLAN', 'PRECISION', 'PRIMARY', 'PRINT', 'PROC',
  'PROCEDURE', 'PUBLIC', 'RAISERROR', 'READ', 'READTEXT', 'RECONFIGURE', 'REFERENCES', 'REPLICATION', 'RESTORE',
  'RESTRICT', 'RETURN', 'REVERT', 'REVOKE', 'RIGHT', 'ROLLBACK', 'ROWCOUNT', 'ROWGUIDCOL', 'RULE', 'SAVE', 'SCHEMA',
  'SECURITYAUDIT', 'SELECT', 'SEMANTICKEYPHRASETABLE', 'SEMANTICSIMILARITYDETAILSTABLE', 'SEMANTICSIMILARITYTABLE',
  'SESSION_USER', 'SET', 'SETUSER', 'SHUTDOWN', 'SOME', 'STATISTICS', 'SYSTEM_USER', 'TABLE', 'TABLESAMPLE', 'TEXTSIZE',
  'THEN', 'TO', 'TOP', 'TRAN', 'TRANSACTION', 'TRIGGER', 'TRUNCATE', 'TRY_CONVERT', 'TSEQUAL', 'UNION', 'UNIQUE',
  'UNPIVOT', 'UPDATE', 'UPDATETEXT', 'USE', 'USER', 'VALUES', 'VARYING', 'VIEW', 'WAITFOR', 'WHEN', 'WHERE', 'WHILE',
  'WITH', 'WITHIN', 'WRITETEXT',
];

export const TSQL_RESERVED_WORDS: ReadonlySet<string> = new Set(RESERVED_WORDS);

// Reserved, but of no use in a script today (or never were). The list doesn't offer them: typing text and Enter would give
// TEXTSIZE. GO is shorter than choosing it from a list.
const NOT_OFFERED: ReadonlySet<string> = new Set([
  'COMPUTE', 'DISK', 'DUMP', 'ERRLVL', 'GO', 'LINENO', 'LOAD', 'OFFSETS', 'READTEXT', 'SECURITYAUDIT', 'SEMANTICKEYPHRASETABLE',
  'SEMANTICSIMILARITYDETAILSTABLE', 'SEMANTICSIMILARITYTABLE', 'SETUSER', 'TEXTSIZE', 'TSEQUAL', 'UPDATETEXT', 'WRITETEXT',
]);

// The words the list offers: the reserved ones, and the words and types people use that aren't reserved.
export const TSQL_KEYWORDS: readonly string[] = [
  ...RESERVED_WORDS.filter(word => !NOT_OFFERED.has(word)),
  'APPLY', 'CAST', 'CATCH', 'CUBE', 'DELETED', 'FIRST', 'FOLLOWING', 'INSERTED', 'ISOLATION', 'LEVEL', 'MATCHED', 'NEXT',
  'NOCOUNT', 'NOLOCK', 'NOWAIT', 'OFFSET', 'ONLY', 'OUTPUT', 'PARTITION', 'PRECEDING', 'RANGE', 'RECOMPILE', 'RETURNS',
  'ROLLUP', 'ROW', 'ROWS', 'SERIALIZABLE', 'SNAPSHOT', 'STATIC', 'THROW', 'TIES', 'TRY', 'TRY_CAST', 'TYPE', 'UNBOUNDED',
  'UNCOMMITTED', 'USING', 'XACT_ABORT',
  'BIGINT', 'BINARY', 'BIT', 'CHAR', 'DATE', 'DATETIME', 'DATETIME2', 'DATETIMEOFFSET', 'DECIMAL', 'FLOAT', 'INT', 'MAX',
  'MONEY', 'NCHAR', 'NUMERIC', 'NVARCHAR', 'REAL', 'ROWVERSION', 'SMALLINT', 'SQL_VARIANT', 'SYSNAME', 'TEXT', 'TIME', 'TIMESTAMP',
  'TINYINT', 'UNIQUEIDENTIFIER', 'VARBINARY', 'VARCHAR', 'XML',
];

// What can follow a finished name, value or ): the next clause or operator, or, without a semicolon, the next statement.
// Short on purpose: an alias is typed here too, and Enter after it should make a line break, not insert a word it
// happens to begin.
export const TSQL_WORDS_AFTER_NAME: readonly string[] = [
  'AND', 'APPLY', 'AS', 'ASC', 'BETWEEN', 'COLLATE', 'CROSS', 'DEFAULT', 'DESC', 'ESCAPE', 'EXCEPT', 'FOR', 'FROM', 'FULL',
  'GROUP', 'HAVING', 'IN', 'INNER', 'INTERSECT', 'INTO', 'IS', 'JOIN', 'LEFT', 'LIKE', 'NOT', 'OFF', 'OFFSET', 'ON',
  'OPTION', 'OR', 'ORDER', 'OUTER', 'OUTPUT', 'OVER', 'PARTITION', 'PERCENT', 'PIVOT', 'RIGHT', 'ROWS', 'THEN',
  'UNION', 'UNPIVOT', 'USING', 'VALUES', 'WHEN', 'WHERE', 'WITH',
  'ALTER', 'BEGIN', 'COMMIT', 'CREATE', 'DECLARE', 'DELETE', 'DROP', 'ELSE', 'END', 'EXEC', 'EXECUTE', 'FETCH', 'IF',
  'INSERT', 'MERGE', 'PRINT', 'RETURN', 'ROLLBACK', 'SELECT', 'SET', 'TRUNCATE', 'UPDATE', 'WHILE',
];

// Letters of the Latin and Cyrillic alphabets, digits, _ @ # and $, not starting with a digit, @, # or $. SQL Server takes
// more letters without quotes, but not all that Unicode has today; quoting the others is always right.
const BARE_NAME = /^[A-Za-z_\u00c0-\u00d6\u00d8-\u00f6\u00f8-\u021f\u0400-\u0481][\w@#$\u00c0-\u00d6\u00d8-\u00f6\u00f8-\u021f\u0400-\u0481]*$/;

// As T-SQL needs it in a statement: [ ] around a name that isn't a regular identifier or is a reserved word, a ] inside
// doubled. Case doesn't matter, so Customers stays bare.
export function quoteTsqlIdentifier(name: string): string {
  return BARE_NAME.test(name) && !TSQL_RESERVED_WORDS.has(name.toUpperCase()) ? name : `[${name.replace(/\]/g, ']]')}]`;
}

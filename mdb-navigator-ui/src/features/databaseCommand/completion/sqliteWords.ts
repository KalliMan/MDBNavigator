// SQLite's words, for the colours (sqliteLanguage.ts) and autocomplete (sqliteSuggestions.ts). SqliteWordsTests, in the server's tests, reads
// this file and compares it with the SQLite library in use: after an update of the library it says what is new.
const words = (list: string): readonly string[] => list.trim().split(/\s+/);

// All of sqlite3_keyword_name (147 in SQLite 3.54), and TRUE and FALSE, which SQLite reads as 1 and 0.
export const SQLITE_KEYWORDS = words(`
ABORT ACTION ADD AFTER ALL ALTER ALWAYS ANALYZE AND AS ASC ATTACH AUTOINCREMENT BEFORE BEGIN BETWEEN BY CASCADE CASE CAST CHECK COLLATE
COLUMN COMMIT CONFLICT CONSTRAINT CREATE CROSS CURRENT CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP DATABASE DEFAULT DEFERRABLE DEFERRED
DELETE DESC DETACH DISTINCT DO DROP EACH ELSE END ESCAPE EXCEPT EXCLUDE EXCLUSIVE EXISTS EXPLAIN FAIL FALSE FILTER FIRST FOLLOWING FOR
FOREIGN FROM FULL GENERATED GLOB GROUP GROUPS HAVING IF IGNORE IMMEDIATE IN INDEX INDEXED INITIALLY INNER INSERT INSTEAD INTERSECT INTO IS
ISNULL JOIN KEY LAST LEFT LIKE LIMIT MATCH MATERIALIZED NATURAL NO NOT NOTHING NOTNULL NULL NULLS OF OFFSET ON OR ORDER OTHERS OUTER OVER
PARTITION PLAN PRAGMA PRECEDING PRIMARY QUERY RAISE RANGE RECURSIVE REFERENCES REGEXP REINDEX RELEASE RENAME REPLACE RESTRICT RETURNING
RIGHT ROLLBACK ROW ROWS SAVEPOINT SELECT SET TABLE TEMP TEMPORARY THEN TIES TO TRANSACTION TRIGGER TRUE UNBOUNDED UNION UNIQUE UPDATE USING
VACUUM VALUES VIEW VIRTUAL WHEN WHERE WINDOW WITH WITHOUT`);

// A column can be declared with any words. These are SQLite's own and the usual ones of other databases, without DATE, which is more often a
// column's name.
export const SQLITE_TYPES = words(`
ANY BIGINT BLOB BOOLEAN CHAR DATETIME DECIMAL DOUBLE FLOAT INT INTEGER NUMERIC NVARCHAR REAL SMALLINT TEXT TIMESTAMP TINYINT VARCHAR`);

// "select distinct name from pragma_function_list", without the operators (LIKE, GLOB, MATCH, ->) and the ones for SQLite's own use.
export const SQLITE_FUNCTIONS = words(`
ABS ACOS ACOSH ASIN ASINH ATAN ATAN2 ATANH AVG BM25 CEIL CEILING CHANGES CHAR COALESCE CONCAT CONCAT_WS COS COSH COUNT CUME_DIST DATE DATETIME
DEGREES DENSE_RANK EXP FIRST_VALUE FLOOR FORMAT GROUP_CONCAT HEX HIGHLIGHT IF IFNULL IIF INSTR JSON JSON_ARRAY JSON_ARRAY_INSERT
JSON_ARRAY_LENGTH JSON_ERROR_POSITION JSON_EXTRACT JSON_GROUP_ARRAY JSON_GROUP_OBJECT JSON_INSERT JSON_OBJECT JSON_PATCH JSON_PRETTY JSON_QUOTE
JSON_REMOVE JSON_REPLACE JSON_SET JSON_TYPE JSON_VALID JSONB JSONB_ARRAY JSONB_ARRAY_INSERT JSONB_EXTRACT JSONB_GROUP_ARRAY JSONB_GROUP_OBJECT
JSONB_INSERT JSONB_OBJECT JSONB_PATCH JSONB_REMOVE JSONB_REPLACE JSONB_SET JULIANDAY LAG LAST_INSERT_ROWID LAST_VALUE LEAD LENGTH LIKELIHOOD
LIKELY LN LOG LOG10 LOG2 LOWER LTRIM MAX MIN MOD NTH_VALUE NTILE NULLIF OCTET_LENGTH PERCENT_RANK PI POW POWER PRINTF QUOTE RADIANS RANDOM
RANDOMBLOB RANK REPLACE ROUND ROW_NUMBER RTRIM SIGN SIN SINH SNIPPET SQLITE_VERSION SQRT STRFTIME STRING_AGG SUBSTR SUBSTRING SUM TAN TANH TIME
TIMEDIFF TOTAL TOTAL_CHANGES TRIM TRUNC TYPEOF UNHEX UNICODE UNISTR UNISTR_QUOTE UNIXEPOCH UNLIKELY UPPER ZEROBLOB`);

// What can be read like a table: each line a name and its columns. pragma_table_info('film') is PRAGMA table_info(film) as a table.
const tableFunctions = `
json_each key value type atom id parent fullkey path
json_tree key value type atom id parent fullkey path
jsonb_each key value type atom id parent fullkey path
jsonb_tree key value type atom id parent fullkey path
pragma_foreign_key_list id seq table from to on_update on_delete match
pragma_index_info seqno cid name
pragma_index_list seq name unique origin partial
pragma_table_info cid name type notnull dflt_value pk
pragma_table_xinfo cid name type notnull dflt_value pk hidden
`;
export const SQLITE_TABLE_FUNCTIONS: ReadonlyMap<string, readonly string[]> = new Map(
  tableFunctions.trim().split('\n').map(line => words(line)).map(([name, ...columns]) => [name, columns]));

// The keywords that aren't taken as a name everywhere without quotes, each tried as a table and as a column. The others are: SQLite reads
// key, first or left as a name where a keyword makes no sense.
export const SQLITE_RESERVED_WORDS: ReadonlySet<string> = new Set(words(`
ADD ALL ALTER AND AS AUTOINCREMENT BETWEEN CASE CAST CHECK COLLATE COMMIT CONSTRAINT CREATE CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP
DEFAULT DEFERRABLE DELETE DISTINCT DROP ELSE ESCAPE EXCEPT EXISTS FALSE FOREIGN FROM GROUP HAVING IF IN INDEX INSERT INTERSECT INTO IS ISNULL
JOIN LIMIT NOT NOTHING NOTNULL NULL ON OR ORDER PRIMARY RAISE REFERENCES RETURNING SELECT SET TABLE THEN TO TRANSACTION TRUE UNION UNIQUE
UPDATE USING VALUES WHEN WHERE WITH`));

// The app refuses ATTACH, DETACH, VACUUM and virtual tables (docs/specs/sqlite.md, decision 12), and SQLite has no function behind REGEXP.
const NOT_OFFERED: ReadonlySet<string> = new Set(['ATTACH', 'DATABASE', 'DETACH', 'REGEXP', 'VACUUM', 'VIRTUAL']);
const OFFERED = SQLITE_KEYWORDS.filter(word => !NOT_OFFERED.has(word));

// Where a value fits. IF and REPLACE are functions there.
export const SQLITE_WORDS_IN_EXPRESSION: readonly string[] = OFFERED.filter(word => !SQLITE_FUNCTIONS.includes(word));

// Where only a word fits: at the start of a statement, after CREATE, and in a declaration or a CAST, which take a type.
export const SQLITE_WORDS: readonly string[] = [...OFFERED, ...SQLITE_TYPES];

// What can follow a name or a value that is finished. Short on purpose: an alias is typed here too, and Enter after it should make a line break,
// not insert a word it happens to begin (from film fi, from department de). So a table has only the words that can stand behind it, by the
// word in front of it.
const AFTER_SOURCE = words(`
AS CROSS EXCEPT FULL GROUP HAVING INDEXED INNER INTERSECT JOIN LEFT LIMIT NATURAL NOT ON ORDER OUTER RETURNING RIGHT UNION USING WHERE WINDOW`);
export const SQLITE_WORDS_AFTER_TABLE: Readonly<Record<'source' | 'INTO' | 'UPDATE', readonly string[]>> = {
  // FROM and JOIN
  source: AFTER_SOURCE,
  INTO: words('AS DEFAULT REPLACE SELECT VALUES WITH'),
  UPDATE: words('AS INDEXED NOT SET'),
};
// With the words that follow the alias of a table.
export const SQLITE_WORDS_AFTER_VALUE: readonly string[] = [...AFTER_SOURCE, ...words(`
AND ASC BETWEEN COLLATE DESC ELSE END ESCAPE FROM GLOB IN IS ISNULL LIKE MATCH NOTNULL NULLS OFFSET OR THEN WHEN`)];
// Only after a ): count(*) FILTER, sum(x) OVER, ON CONFLICT (id) DO, INSERT INTO t (id) VALUES.
export const SQLITE_WORDS_AFTER_BRACKET = words('DO FILTER OVER SELECT VALUES');
// Only in the brackets of OVER and WINDOW: PARTITION BY a ROWS BETWEEN 1 PRECEDING AND CURRENT ROW EXCLUDE TIES.
export const SQLITE_WORDS_IN_WINDOW = words('CURRENT EXCLUDE FOLLOWING GROUPS NO OTHERS PARTITION PRECEDING RANGE ROW ROWS TIES UNBOUNDED');

// SQLite takes every character beyond ASCII as a letter. Those that aren't letters, marks or digits get quotes all the same: a no-break space
// in a name can't be seen without them.
const BARE_NAME = /^[\p{L}\p{M}_][\p{L}\p{M}\p{N}_$]*$/u;

// "name" where quotes are needed, a " inside doubled. Case doesn't matter, so Customers stays bare.
export function quoteSqliteIdentifier(name: string): string {
  return BARE_NAME.test(name) && !SQLITE_RESERVED_WORDS.has(name.toUpperCase()) ? name : `"${name.replace(/"/g, '""')}"`;
}

// SQLite compares names without regard to case for A to Z only: É and é are two.
export const sqliteNameKey = (name: string) => name.replace(/[A-Z]+/g, letters => letters.toLowerCase());

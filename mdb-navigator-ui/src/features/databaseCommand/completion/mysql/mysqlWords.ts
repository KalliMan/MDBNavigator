// How MySQL and MariaDB read a name, for completion in MySQL tabs (editor language mysql). Like sqlIdentifiers.ts for PostgreSQL
// and tsqlWords.ts for SQL Server.

// The words either server refuses as a bare table name, column name or alias: MySQL 8.4's and 9.7's reserved words (their
// information_schema.KEYWORDS, RESERVED = 1, plus SQL_BUFFER_RESULT and SQL_NO_CACHE, which a SELECT reads as its options), and
// MariaDB 11.8's (every word of its KEYWORDS tried as a name). One list for both, because a MySQL tab doesn't know which of the two
// it is, and a backtick too many is never wrong. Also two words that aren't reserved but fail where completion puts a name: MariaDB
// reads INSERT INTO value (x) as its VALUE clause, and MySQL DELETE quick FROM quick JOIN ... as the QUICK option.
// docs/plans/2.10f-autocomplete-assistant.md says how to check it again.
export const MYSQL_RESERVED_WORDS: ReadonlySet<string> = new Set([
  'accessible', 'add', 'all', 'alter', 'analyze', 'and', 'as', 'asc', 'asensitive', 'before', 'between', 'bigint',
  'binary', 'blob', 'both', 'by', 'call', 'cascade', 'case', 'change', 'char', 'character', 'check', 'collate', 'column',
  'condition', 'constraint', 'continue', 'convert', 'create', 'cross', 'cube', 'cume_dist', 'current_date',
  'current_role', 'current_time', 'current_timestamp', 'current_user', 'cursor', 'database', 'databases', 'day_hour',
  'day_microsecond', 'day_minute', 'day_second', 'dec', 'decimal', 'declare', 'default', 'delayed', 'delete',
  'delete_domain_id', 'dense_rank', 'desc', 'describe', 'deterministic', 'distinct', 'distinctrow', 'div',
  'do_domain_ids', 'double', 'drop', 'dual', 'each', 'else', 'elseif', 'empty', 'enclosed', 'escaped', 'except',
  'exists', 'exit', 'explain', 'external', 'false', 'fetch', 'first_value', 'float', 'float4', 'float8', 'for', 'force',
  'foreign', 'from', 'fulltext', 'function', 'generated', 'get', 'grant', 'group', 'grouping', 'groups', 'having',
  'high_priority', 'hour_microsecond', 'hour_minute', 'hour_second', 'if', 'ignore', 'ignore_domain_ids', 'in', 'index',
  'infile', 'inner', 'inout', 'insensitive', 'insert', 'int', 'int1', 'int2', 'int3', 'int4', 'int8', 'integer',
  'intersect', 'interval', 'into', 'io_after_gtids', 'io_before_gtids', 'is', 'iterate', 'join', 'json_table', 'key',
  'keys', 'kill', 'lag', 'last_value', 'lateral', 'lead', 'leading', 'leave', 'left', 'library', 'like', 'limit',
  'linear', 'lines', 'load', 'localtime', 'localtimestamp', 'lock', 'long', 'longblob', 'longtext', 'loop',
  'low_priority', 'master_demote_to_replica', 'master_demote_to_slave', 'match', 'maxvalue', 'mediumblob', 'mediumint',
  'mediumtext', 'middleint', 'minute_microsecond', 'minute_second', 'mod', 'modifies', 'natural', 'no_write_to_binlog',
  'not', 'nth_value', 'ntile', 'null', 'numeric', 'of', 'offset', 'on', 'optimize', 'optimizer_costs', 'option',
  'optionally', 'or', 'order', 'out', 'outer', 'outfile', 'over', 'page_checksum', 'parse_vcol_expr', 'partition',
  'percent_rank', 'portion', 'precision', 'primary', 'procedure', 'purge', 'qualify', 'quick', 'range', 'rank', 'read',
  'read_write', 'reads', 'real', 'recursive', 'ref_system_id', 'references', 'regexp', 'release', 'rename', 'repeat',
  'replace', 'require', 'resignal', 'restrict', 'return', 'returning', 'revoke', 'right', 'rlike', 'row', 'row_number',
  'rows', 'schema', 'schemas', 'second_microsecond', 'select', 'sensitive', 'separator', 'set', 'show', 'signal',
  'smallint', 'spatial', 'specific', 'sql', 'sql_after_gtids', 'sql_before_gtids', 'sql_big_result', 'sql_buffer_result',
  'sql_cache', 'sql_calc_found_rows', 'sql_no_cache', 'sql_small_result', 'sqlexception', 'sqlstate', 'sqlwarning',
  'ssl', 'starting', 'stats_auto_recalc', 'stats_persistent', 'stats_sample_pages', 'stored', 'straight_join', 'system',
  'table', 'tablesample', 'terminated', 'then', 'tinyblob', 'tinyint', 'tinytext', 'to', 'trailing', 'trigger', 'true',
  'undo', 'union', 'unique', 'unlock', 'unsigned', 'update', 'usage', 'use', 'using', 'utc_date', 'utc_time',
  'utc_timestamp', 'value', 'values', 'varbinary', 'varchar', 'varcharacter', 'varying', 'vector', 'virtual', 'when', 'where',
  'while', 'window', 'with', 'write', 'xor', 'year_month', 'zerofill'
]);

// The character sets: _latin1 'x' is a text in that set, so the server reads such a word as the start of one, not as a name.
const CHARSET_INTRODUCERS: ReadonlySet<string> = new Set([
  '_armscii8', '_ascii', '_big5', '_binary', '_cp1250', '_cp1251', '_cp1256', '_cp1257', '_cp850', '_cp852', '_cp866', '_cp932',
  '_dec8', '_eucjpms', '_euckr', '_filename', '_gb18030', '_gb2312', '_gbk', '_geostd8', '_greek', '_hebrew', '_hp8', '_keybcs2',
  '_koi8r', '_koi8u', '_latin1', '_latin2', '_latin5', '_latin7', '_macce', '_macroman', '_sjis', '_swe7', '_tis620', '_ucs2',
  '_ujis', '_utf16', '_utf16le', '_utf32', '_utf8', '_utf8mb3', '_utf8mb4',
]);

// Bare: ASCII letters, digits, _ and $, and the letters, marks and digits of Unicode's first 65,536 characters (the servers take
// every character from U+0080 to U+FFFF; spaces and signs among them are quoted anyway, so that a reader sees where the name ends).
// Not first: a digit (1e5 is a number) or $ (deprecated by MySQL 8.0.32).
const BARE = /^[A-Za-z_\p{L}][\w$\p{L}\p{M}\p{N}]*$/u;

// As a statement needs it: bare where it can be, otherwise in backticks, with a backtick inside doubled. Backticks mean a name in
// every sql_mode; " does only with ANSI_QUOTES.
export function quoteMySqlIdentifier(name: string): string {
  const lower = name.toLowerCase();
  if (BARE.test(name) && !/[\uD800-\uDFFF]/.test(name) && !MYSQL_RESERVED_WORDS.has(lower) && !CHARSET_INTRODUCERS.has(lower)) {
    return name;
  }
  return '`' + name.replace(/`/g, '``') + '`';
}

// The keywords of either server that aren't in MYSQL_RESERVED_WORDS (their information_schema.KEYWORDS). They work bare as a
// table or column name, but a stored function called by one fails: MySQL 8.4 refuses SELECT code() for 457 of them and
// MariaDB 11.8 for 118, and both take it in backticks. So a routine named like one gets backticks (a procedure too: CALL
// takes either).
const MYSQL_KEYWORDS: ReadonlySet<string> = new Set([
  'account', 'action', 'active', 'admin', 'after', 'against', 'aggregate', 'algorithm', 'always', 'any', 'array', 'ascii',
  'assign_gtids_to_anonymous_transactions', 'at', 'atomic', 'attribute', 'authentication', 'authors', 'auto',
  'auto_increment', 'autoextend_size', 'avg', 'avg_row_length', 'backup', 'begin', 'bernoulli', 'binlog', 'bit', 'block',
  'body', 'bool', 'boolean', 'btree', 'buckets', 'bulk', 'byte', 'cache', 'cascaded', 'catalog_name', 'chain',
  'challenge_response', 'changed', 'channel', 'charset', 'checkpoint', 'checksum', 'cipher', 'class_origin', 'client',
  'clob', 'clone', 'close', 'coalesce', 'code', 'collation', 'column_add', 'column_check', 'column_create', 'column_delete',
  'column_format', 'column_get', 'column_name', 'columns', 'comment', 'commit', 'committed', 'compact', 'completion',
  'component', 'compressed', 'compression', 'concurrent', 'connection', 'consistent', 'constraint_catalog',
  'constraint_name', 'constraint_schema', 'contains', 'context', 'contributors', 'cpu', 'current', 'current_pos',
  'cursor_name', 'cycle', 'data', 'datafile', 'date', 'datetime', 'day', 'deallocate', 'default_auth', 'definer',
  'definition', 'delay_key_write', 'des_key_file', 'description', 'diagnostics', 'directory', 'disable', 'discard', 'disk',
  'do', 'dumpfile', 'duplicate', 'dynamic', 'elsif', 'enable', 'encryption', 'end', 'ends', 'enforced', 'engine',
  'engine_attribute', 'engines', 'enum', 'error', 'errors', 'escape', 'event', 'events', 'every', 'examined', 'exception',
  'exchange', 'exclude', 'execute', 'expansion', 'expire', 'export', 'extended', 'extent_size', 'factor',
  'failed_login_attempts', 'fast', 'faults', 'federated', 'fields', 'file', 'file_block_size', 'filter', 'finish', 'first',
  'fixed', 'flush', 'following', 'follows', 'format', 'found', 'full', 'general', 'generate', 'geomcollection', 'geometry',
  'geometrycollection', 'get_format', 'get_source_public_key', 'global', 'goto', 'grants', 'group_replication', 'gtid_only',
  'gtids', 'handler', 'hard', 'hash', 'help', 'histogram', 'history', 'host', 'hosts', 'hour', 'id', 'identified',
  'ignore_server_ids', 'ignored', 'immediate', 'import', 'inactive', 'increment', 'indexes', 'initial', 'initial_size',
  'initiate', 'insert_method', 'install', 'instance', 'invisible', 'invoker', 'io', 'io_thread', 'ipc', 'isolation',
  'isopen', 'issuer', 'json', 'json_value', 'key_block_size', 'keyring', 'language', 'last', 'lastval', 'leaves', 'less',
  'level', 'linestring', 'list', 'local', 'locked', 'locks', 'log', 'logfile', 'logs', 'manual', 'master',
  'master_connect_retry', 'master_delay', 'master_gtid_pos', 'master_heartbeat_period', 'master_host', 'master_log_file',
  'master_log_pos', 'master_password', 'master_port', 'master_server_id', 'master_ssl', 'master_ssl_ca',
  'master_ssl_capath', 'master_ssl_cert', 'master_ssl_cipher', 'master_ssl_crl', 'master_ssl_crlpath', 'master_ssl_key',
  'master_ssl_verify_server_cert', 'master_use_gtid', 'master_user', 'max_connections_per_hour', 'max_queries_per_hour',
  'max_rows', 'max_size', 'max_statement_time', 'max_updates_per_hour', 'max_user_connections', 'medium', 'member',
  'memory', 'merge', 'message_text', 'microsecond', 'migrate', 'min_rows', 'minus', 'minute', 'minvalue', 'mode', 'modify',
  'monitor', 'month', 'multilinestring', 'multipoint', 'multipolygon', 'mutex', 'mysql', 'mysql_errno', 'name', 'names',
  'national', 'nchar', 'ndb', 'ndbcluster', 'nested', 'network_namespace', 'never', 'new', 'next', 'nextval', 'no',
  'no_wait', 'nocache', 'nocopy', 'nocycle', 'nodegroup', 'nomaxvalue', 'nominvalue', 'none', 'notfound', 'nowait', 'nulls',
  'number', 'nvarchar', 'off', 'oj', 'old', 'old_password', 'one', 'online', 'only', 'open', 'optional', 'options',
  'ordinality', 'organization', 'others', 'overlaps', 'owner', 'pack_keys', 'package', 'page', 'parallel', 'parse_tree',
  'parser', 'partial', 'partitioning', 'partitions', 'password', 'password_lock_time', 'path', 'period', 'persist',
  'persist_only', 'persistent', 'phase', 'plugin', 'plugin_dir', 'plugins', 'point', 'polygon', 'port', 'precedes',
  'preceding', 'prepare', 'preserve', 'prev', 'previous', 'privilege_checks_user', 'privileges', 'process', 'processlist',
  'profile', 'profiles', 'proxy', 'quarter', 'query', 'raise', 'random', 'raw', 'read_only', 'rebuild', 'record', 'recover',
  'redo_buffer_size', 'redofile', 'redundant', 'reference', 'registration', 'relay', 'relay_log_file', 'relay_log_pos',
  'relay_thread', 'relaylog', 'reload', 'remove', 'reorganize', 'repair', 'repeatable', 'replay', 'replica', 'replica_pos',
  'replicas', 'replicate_do_db', 'replicate_do_table', 'replicate_ignore_db', 'replicate_ignore_table',
  'replicate_rewrite_db', 'replicate_wild_do_table', 'replicate_wild_ignore_table', 'replication', 'require_row_format',
  'require_table_primary_key_check', 'reset', 'resource', 'respect', 'restart', 'restore', 'resume', 'retain',
  'returned_sqlstate', 'returns', 'reuse', 'reverse', 'role', 'rollback', 'rollup', 'rotate', 'routine', 'row_count',
  'row_format', 'rowcount', 'rownum', 'rowtype', 'rtree', 's3', 'savepoint', 'schedule', 'schema_name', 'second',
  'secondary', 'secondary_engine', 'secondary_engine_attribute', 'secondary_load', 'secondary_unload', 'security',
  'sequence', 'serial', 'serializable', 'server', 'session', 'setval', 'share', 'shutdown', 'signed', 'simple', 'skip',
  'slave', 'slave_pos', 'slaves', 'slow', 'snapshot', 'socket', 'soft', 'some', 'soname', 'sounds', 'source',
  'source_auto_position', 'source_bind', 'source_compression_algorithms', 'source_connect_retry',
  'source_connection_auto_failover', 'source_delay', 'source_heartbeat_period', 'source_host', 'source_log_file',
  'source_log_pos', 'source_password', 'source_port', 'source_public_key_path', 'source_retry_count', 'source_ssl',
  'source_ssl_ca', 'source_ssl_capath', 'source_ssl_cert', 'source_ssl_cipher', 'source_ssl_crl', 'source_ssl_crlpath',
  'source_ssl_key', 'source_ssl_verify_server_cert', 'source_tls_ciphersuites', 'source_tls_version', 'source_user',
  'source_zstd_compression_level', 'sql_after_mts_gaps', 'sql_thread', 'sql_tsi_day', 'sql_tsi_hour', 'sql_tsi_minute',
  'sql_tsi_month', 'sql_tsi_quarter', 'sql_tsi_second', 'sql_tsi_week', 'sql_tsi_year', 'srid', 'stacked', 'stage', 'start',
  'starts', 'statement', 'status', 'stop', 'storage', 'stream', 'string', 'subclass_origin', 'subject', 'subpartition',
  'subpartitions', 'super', 'suspend', 'swaps', 'switches', 'sysdate', 'system_time', 'table_checksum', 'table_name',
  'tables', 'tablespace', 'temporary', 'temptable', 'text', 'than', 'thread_priority', 'threads', 'ties', 'time',
  'timestamp', 'timestampadd', 'timestampdiff', 'tls', 'transaction', 'transactional', 'triggers', 'truncate', 'type',
  'types', 'unbounded', 'uncommitted', 'undefined', 'undo_buffer_size', 'undofile', 'unicode', 'uninstall', 'unknown',
  'unregister', 'until', 'upgrade', 'url', 'use_frm', 'user', 'user_resources', 'validation', 'varchar2', 'variables',
  'vcpu', 'versioning', 'via', 'view', 'visible', 'wait', 'warnings', 'week', 'weight_string', 'within', 'without', 'work',
  'wrapper', 'x509', 'xa', 'xid', 'xml', 'year', 'zone',
]);

// For a procedure or function: as quoteMySqlIdentifier, and in backticks when its name is a keyword (MYSQL_KEYWORDS). A
// function named like one of the server's own (COALESCE, FORMAT) means the server's own also in backticks; only its database in
// front helps, which completion doesn't write.
export function quoteMySqlRoutineName(name: string): string {
  return MYSQL_KEYWORDS.has(name.toLowerCase()) ? '`' + name.replace(/`/g, '``') + '`' : quoteMySqlIdentifier(name);
}

// `My ``x``` -> My `x`. A bare name stays as it is: MySQL doesn't fold case, and whether case matters is the database's
// (CompletionSchema.caseSensitive).
export function unquoteMySqlIdentifier(text: string): string {
  const trimmed = text.trim();
  if (trimmed.length >= 2 && trimmed.startsWith('`') && trimmed.endsWith('`')) {
    return trimmed.slice(1, -1).replace(/``/g, '`');
  }
  return trimmed;
}

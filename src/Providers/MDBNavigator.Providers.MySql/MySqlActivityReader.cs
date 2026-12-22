using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Activity;
using MySqlConnector;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.MySql
{
    // Reads the server's process list, InnoDB's transactions and locks, MySQL's metadata locks and the table sizes as the
    // connection's own user, and stops a session with KILL QUERY or KILL. Nothing here widens what that user may see or do:
    // without PROCESS the server lists only the user's own sessions (MissingPermission says so), and it refuses to stop
    // another user's session without CONNECTION_ADMIN or SUPER (MariaDB: CONNECTION ADMIN), with its own message.
    // One reader for both servers; where they differ, MySqlServerInfo says which one this is.
    internal sealed class MySqlActivityReader : IActivityReader
    {
        // The privilege that shows other users' sessions, and InnoDB's transactions and locks.
        internal const string ProcessPrivilege = "PROCESS";

        internal const string KeyRequired = "SessionKey is required: after a restart, or behind an address with several servers, "
            + "a session's number can name another session. Take it from the session list.";

        internal const string NoPerformanceSchema = "This MySQL server lists no locks: its performance_schema is off.";

        // The app's limits, as PostgreSQL's and SQL Server's.
        private const int MaxSessions = 500;
        private const int MaxLocks = 1000;
        private const int MaxTables = 200;

        private readonly MySqlConnection _connection;
        private readonly MySqlServerInfo _server;

        public MySqlActivityReader(MySqlConnection connection, MySqlServerInfo server)
        {
            _connection = connection;
            _server = server;
        }

        // Client sessions only (not the event scheduler, not a replica's own threads), and never this connection's own: it would
        // always show itself reading the list, and ending it would end the request. A number above int's range (after more than
        // two billion connections since the server started) can't travel in the API's pid, so such a session isn't listed.
        private const string Clients = "p.ID <> CONNECTION_ID() AND p.ID <= 2147483647 AND p.COMMAND <> 'Daemon' AND NOT (p.USER <=> 'system user')";

        // Running something. MariaDB shows an idle session whose query was cancelled as Killed, without a statement, until it runs
        // its next one (measured).
        private const string Active = "p.COMMAND <> 'Sleep' AND NOT (p.COMMAND = 'Killed' AND p.INFO IS NULL)";

        // What the user may read, asked of information_schema.TABLES, which lists only the tables the user has a privilege on
        // (also through a role): MySQL's performance_schema tables need SELECT on them, which PROCESS doesn't give. And the
        // server's name, port and id, which the session keys include (SessionKey).
        private const string ProbeSql = @"
SELECT @@performance_schema AS PerformanceSchema,
       EXISTS (SELECT 1 FROM information_schema.TABLES WHERE TABLE_SCHEMA = 'performance_schema' AND TABLE_NAME = 'data_lock_waits') AS SeesLockWaits,
       EXISTS (SELECT 1 FROM information_schema.TABLES WHERE TABLE_SCHEMA = 'performance_schema' AND TABLE_NAME = 'session_connect_attrs') AS SeesAllAttributes,
       EXISTS (SELECT 1 FROM information_schema.TABLES WHERE TABLE_SCHEMA = 'performance_schema' AND TABLE_NAME = 'session_account_connect_attrs') AS SeesOwnAttributes,
       CONCAT_WS(' ', @@hostname, @@port, @@server_id) AS Server;";

        private async Task<Probe> ProbeAsync(CancellationToken ct)
            => await _connection.QuerySingleAsync<Probe>(MySqlCommands.Command(ProbeSql, ct: ct));

        // MySQL's performance_schema.processlist also lists a session whose transaction is being rolled back after KILL, which
        // information_schema.PROCESSLIST (deprecated there) leaves out (measured on 8.4). With performance_schema off it is empty,
        // and information_schema's is the only one. MariaDB has only that one.
        private string ProcessList(Probe probe)
            => !_server.IsMariaDb && probe.PerformanceSchema != 0 ? "performance_schema.processlist" : "information_schema.PROCESSLIST";

        // withTransactions: with InnoDB's transactions, which need PROCESS. Active ones first, then those in a transaction, so the
        // limit cuts idle ones; the longest-running first. A transaction's start is in the server's own time zone whatever the
        // session's (measured), hence SYSTEM; the session is reset before the pool hands it out again.
        internal static string SessionsSql(string processList, bool withTransactions)
        {
            var transactions = withTransactions
                ? @"
LEFT JOIN (SELECT trx_mysql_thread_id AS Id, MIN(trx_started) AS Started, MAX(trx_state = 'ROLLING BACK') AS RollingBack,
                  MAX(trx_state = 'LOCK WAIT') AS LockWait
           FROM information_schema.INNODB_TRX GROUP BY trx_mysql_thread_id) t ON t.Id = p.ID"
                : @"
LEFT JOIN (SELECT NULL AS Id, NULL AS Started, NULL AS RollingBack, NULL AS LockWait) t ON FALSE";
            // MySQL checks PROCESS only when it fills INNODB_TRX, which it skips when no session is left to join it to (measured on
            // 8.4: a user without PROCESS and without other sessions got no error). Counting the transactions first always checks.
            var check = withTransactions ? @"
SELECT COUNT(*) FROM information_schema.INNODB_TRX;" : "";
            return $@"
SET time_zone = 'SYSTEM';{check}
SELECT x.Pid, x.UserName, x.ClientAddress, x.`Database`, x.State, x.StateText, x.LockWait, x.QuerySeconds, x.TransactionSeconds, x.Query
FROM (SELECT p.ID AS Pid, p.USER AS UserName, p.HOST AS ClientAddress, p.DB AS `Database`,
             CASE WHEN t.RollingBack THEN 'rolling back'
                  WHEN {Active} THEN 'active'
                  WHEN t.Started IS NOT NULL THEN 'idle in transaction'
                  ELSE 'idle' END AS State,
             p.STATE AS StateText, COALESCE(t.LockWait, 0) AS LockWait, p.TIME AS QuerySeconds,
             CAST(UNIX_TIMESTAMP() - UNIX_TIMESTAMP(t.Started) AS SIGNED) AS TransactionSeconds, LEFT(p.INFO, 2000) AS Query
      FROM {processList} p{transactions}
      WHERE {Clients}) x
ORDER BY CASE x.State WHEN 'idle' THEN 2 WHEN 'idle in transaction' THEN 1 ELSE 0 END, x.QuerySeconds DESC, x.Pid
LIMIT {MaxSessions};";
        }

        // Who waits for whose InnoDB lock, by session. MariaDB lists the waits in information_schema; MySQL only in
        // performance_schema, which needs SELECT on it. Null when the user can't read them: then no session has blockers.
        // Both need PROCESS for INNODB_TRX, as the sessions query does.
        private string? BlockersSql(Probe probe)
        {
            if (_server.IsMariaDb)
            {
                return @"
SELECT DISTINCT r.trx_mysql_thread_id AS Waiting, b.trx_mysql_thread_id AS Blocking
FROM information_schema.INNODB_LOCK_WAITS w
JOIN information_schema.INNODB_TRX r ON r.trx_id = w.requesting_trx_id
JOIN information_schema.INNODB_TRX b ON b.trx_id = w.blocking_trx_id;";
            }
            return probe.PerformanceSchema != 0 && probe.SeesLockWaits != 0
                ? @"
SELECT DISTINCT r.trx_mysql_thread_id AS Waiting, b.trx_mysql_thread_id AS Blocking
FROM performance_schema.data_lock_waits w
JOIN information_schema.INNODB_TRX r ON r.trx_id = w.REQUESTING_ENGINE_TRANSACTION_ID
JOIN information_schema.INNODB_TRX b ON b.trx_id = w.BLOCKING_ENGINE_TRANSACTION_ID;"
                : null;
        }

        // The program name a client sent (the app's own connections: MDBNavigator, MySqlClient.ApplicationName). Every session's
        // with SELECT on performance_schema.session_connect_attrs; else those of the same user from the same client host as this
        // connection (performance_schema's "account"), which both servers show everyone (measured). Null without
        // performance_schema, which is off by default on MariaDB.
        private static string? AttributesSql(Probe probe)
        {
            var table = probe.PerformanceSchema == 0 ? null
                : probe.SeesAllAttributes != 0 ? "session_connect_attrs"
                : probe.SeesOwnAttributes != 0 ? "session_account_connect_attrs"
                : null;
            return table is null ? null : $@"
SELECT PROCESSLIST_ID AS Pid, ATTR_VALUE AS Name FROM performance_schema.{table} WHERE ATTR_NAME = 'program_name';";
        }

        public async Task<ServerSessions> GetSessions(CancellationToken ct = default)
        {
            var probe = await ProbeAsync(ct);
            var processList = ProcessList(probe);
            var blockersSql = BlockersSql(probe);
            var attributesSql = AttributesSql(probe);
            string? missing = null;
            List<SessionRow> rows;
            List<WaitRow> waits = [];
            List<AttributeRow> attributes = [];
            try
            {
                using var multi = await _connection.QueryMultipleAsync(MySqlCommands.Command(
                    SessionsSql(processList, withTransactions: true) + blockersSql + attributesSql, ct: ct));
                await multi.ReadSingleAsync<long>();
                rows = (await multi.ReadAsync<SessionRow>()).ToList();
                if (blockersSql is not null) waits = (await multi.ReadAsync<WaitRow>()).ToList();
                if (attributesSql is not null) attributes = (await multi.ReadAsync<AttributeRow>()).ToList();
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.SpecifiedAccessDeniedError)
            {
                // No PROCESS: the server lists only the user's own sessions, and no transactions.
                missing = ProcessPrivilege;
                using var multi = await _connection.QueryMultipleAsync(MySqlCommands.Command(
                    SessionsSql(processList, withTransactions: false) + attributesSql, ct: ct));
                rows = (await multi.ReadAsync<SessionRow>()).ToList();
                if (attributesSql is not null) attributes = (await multi.ReadAsync<AttributeRow>()).ToList();
            }

            // Blocking 0: a transaction without a session (a prepared XA one its client left, or one recovered after a crash).
            // There is no session to name; the waiter still shows "InnoDB lock wait".
            var blockers = waits.Where(w => w.Waiting != w.Blocking && w.Blocking > 0 && w.Blocking <= int.MaxValue)
                .GroupBy(w => w.Waiting)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.Select(w => (int)w.Blocking).Distinct().Order().ToList());
            var names = attributes.GroupBy(a => a.Pid).ToDictionary(g => g.Key, g => g.First().Name);
            return new ServerSessions
            {
                Sessions = rows.Select(r => new ServerSession
                {
                    Pid = (int)r.Pid,
                    SessionKey = SessionKey(r.Pid, r.UserName, r.ClientAddress, probe.Server),
                    Database = r.Database,
                    UserName = r.UserName,
                    ApplicationName = names.GetValueOrDefault(r.Pid),
                    ClientAddress = r.ClientAddress,
                    State = r.State,
                    WaitEvent = r.State == "active" ? WaitText(r.LockWait != 0, r.StateText) : null,
                    QuerySeconds = r.QuerySeconds,
                    TransactionSeconds = r.TransactionSeconds,
                    Query = r.Query,
                    BlockedBy = blockers.GetValueOrDefault(r.Pid) ?? []
                }).ToList(),
                MissingPermission = missing
            };
        }

        // MySQL: InnoDB's locks and the server's metadata locks, from performance_schema, which needs SELECT on data_locks,
        // metadata_locks and threads; without it the server's refusal names the table. One row per session, kind, mode, state and
        // table, with how many: one UPDATE can hold 400,000 row locks (measured: 1.4 s to read). Metadata locks are what an
        // ALTER waits for behind an open transaction, and every query on the table behind that ALTER; InnoDB doesn't list them.
        private static readonly string MySqlLocksSql = $@"
SELECT l.Pid, l.UserName, l.`Database`, l.LockType, l.Mode, l.Granted, l.Locks, l.Relation, LEFT(p.INFO, 500) AS Query
FROM (SELECT t.PROCESSLIST_ID AS Pid, t.PROCESSLIST_USER AS UserName, d.OBJECT_SCHEMA AS `Database`, d.LOCK_TYPE AS LockType,
             d.LOCK_MODE AS Mode, d.LOCK_STATUS = 'GRANTED' AS Granted, d.OBJECT_NAME AS Relation, COUNT(*) AS Locks
      FROM performance_schema.data_locks d JOIN performance_schema.threads t ON t.THREAD_ID = d.THREAD_ID
      WHERE t.PROCESSLIST_ID <> CONNECTION_ID() AND t.PROCESSLIST_ID <= 2147483647
      GROUP BY t.PROCESSLIST_ID, t.PROCESSLIST_USER, d.OBJECT_SCHEMA, d.OBJECT_NAME, d.LOCK_TYPE, d.LOCK_MODE, d.LOCK_STATUS
      UNION ALL
      SELECT t.PROCESSLIST_ID, t.PROCESSLIST_USER, m.OBJECT_SCHEMA, CONCAT('METADATA ', m.OBJECT_TYPE), m.LOCK_TYPE,
             m.LOCK_STATUS = 'GRANTED', m.OBJECT_NAME, COUNT(*)
      FROM performance_schema.metadata_locks m JOIN performance_schema.threads t ON t.THREAD_ID = m.OWNER_THREAD_ID
      WHERE t.PROCESSLIST_ID <> CONNECTION_ID() AND t.PROCESSLIST_ID <= 2147483647
      GROUP BY t.PROCESSLIST_ID, t.PROCESSLIST_USER, m.OBJECT_SCHEMA, m.OBJECT_NAME, m.OBJECT_TYPE, m.LOCK_TYPE, m.LOCK_STATUS
      ORDER BY Granted, Pid, LockType, `Database`, Relation, Mode
      LIMIT {MaxLocks}) l
LEFT JOIN performance_schema.processlist p ON p.ID = l.Pid
ORDER BY l.Granted, l.Pid, l.LockType, l.`Database`, l.Relation, l.Mode;";

        // MariaDB lists an InnoDB lock only while a session waits for it: the lock waited for, and the one that holds it up. A lock
        // that is requested in a wait is the one not granted. Needs PROCESS; without it the server's refusal.
        private static readonly string MariaDbLocksSql = $@"
SELECT t.trx_mysql_thread_id AS Pid, p.USER AS UserName, l.lock_table AS LockTable, l.lock_type AS LockType, l.lock_mode AS Mode,
       w.requested_lock_id IS NULL AS Granted, 1 AS Locks, LEFT(p.INFO, 500) AS Query
FROM information_schema.INNODB_LOCKS l
JOIN information_schema.INNODB_TRX t ON t.trx_id = l.lock_trx_id
LEFT JOIN (SELECT DISTINCT requested_lock_id FROM information_schema.INNODB_LOCK_WAITS) w ON w.requested_lock_id = l.lock_id
LEFT JOIN information_schema.PROCESSLIST p ON p.ID = t.trx_mysql_thread_id
WHERE t.trx_mysql_thread_id <> CONNECTION_ID() AND t.trx_mysql_thread_id <= 2147483647
ORDER BY Granted, Pid, LockType, LockTable, Mode
LIMIT {MaxLocks};";

        public async Task<ServerLocks> GetLocks(CancellationToken ct = default)
        {
            if (_server.IsMariaDb)
            {
                var rows = await _connection.QueryAsync<LockRow>(MySqlCommands.Command(MariaDbLocksSql, ct: ct));
                return new ServerLocks
                {
                    Locks = rows.Select(r =>
                    {
                        var (database, table) = SplitLockTable(r.LockTable);
                        return ToLock(r, database, table);
                    }).ToList(),
                    OnlyWaitedFor = true
                };
            }

            if ((await ProbeAsync(ct)).PerformanceSchema == 0)
            {
                throw new NotSupportedException(NoPerformanceSchema);
            }
            var locks = await _connection.QueryAsync<LockRow>(MySqlCommands.Command(MySqlLocksSql, ct: ct));
            return new ServerLocks { Locks = locks.Select(r => ToLock(r, r.Database, r.Relation)).ToList() };
        }

        private static ServerLock ToLock(LockRow row, string? database, string? relation) => new()
        {
            Pid = (int)row.Pid,
            UserName = row.UserName,
            Database = database,
            LockType = LockTypeText(row.LockType, row.Locks),
            Mode = row.Mode,
            Granted = row.Granted != 0,
            Relation = relation,
            Query = row.Query
        };

        // The open database's tables (DATABASE(): the connection is opened in the database asked for), as the tree lists them,
        // largest first. Neither server waits here for a table another session is creating or changing:
        // - MariaDB reads every table's statistics by opening it, which waits for such a table for lock_wait_timeout, a day by
        //   default, and then gives NULL with a warning (measured: CREATE TABLE ... SELECT). With 0 it gives NULL at once: those
        //   tables are left out and counted in LockedTables.
        // - MySQL doesn't list a table that CREATE TABLE ... SELECT is making, and gives its last statistics for one an ALTER holds
        //   exclusively (measured). Its lock_wait_timeout can't be below 1 second: the safety net.
        // MySQL keeps statistics for up to a day (information_schema_stats_expiry); 0 reads them now. Both settings belong to the
        // session, which is reset before the pool hands it out again.
        private string TableSizesSql => $@"
{(_server.IsMariaDb ? "SET SESSION lock_wait_timeout = 0;" : "SET SESSION information_schema_stats_expiry = 0, lock_wait_timeout = 1;")}
SELECT TABLE_SCHEMA AS `Schema`, TABLE_NAME AS Name, TABLE_ROWS AS EstimatedRows, COALESCE(DATA_LENGTH, 0) AS TableBytes,
       COALESCE(INDEX_LENGTH, 0) AS IndexBytes, COALESCE(DATA_LENGTH, 0) + COALESCE(INDEX_LENGTH, 0) AS TotalBytes
FROM information_schema.TABLES
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED') AND ENGINE IS NOT NULL
ORDER BY TotalBytes DESC, Name
LIMIT {MaxTables};
SELECT COUNT(*) FROM information_schema.TABLES
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED') AND ENGINE IS NULL;";

        public async Task<TableSizes> GetTableSizes(CancellationToken ct = default)
        {
            using var multi = await _connection.QueryMultipleAsync(MySqlCommands.Command(TableSizesSql, ct: ct));
            return new TableSizes
            {
                Tables = (await multi.ReadAsync<TableSize>()).ToList(),
                LockedTables = (int)await multi.ReadSingleAsync<long>()
            };
        }

        public Task<bool> CancelQuery(int pid, string? sessionKey, CancellationToken ct = default) => KillAsync("KILL QUERY", pid, sessionKey, ct);

        public Task<bool> TerminateSession(int pid, string? sessionKey, CancellationToken ct = default) => KillAsync("KILL", pid, sessionKey, ct);

        // Session numbers only grow while the server runs, but start again after a restart, and an address can lead to several
        // servers (a load balancer, a proxy): there the same number is somebody else's session, and KILL knows only the number.
        // So the session must still be listed with the key the user saw: its number, user and client address and port, on the same
        // server. This connection asks and kills, so both happen on one server.
        // KILL takes no parameter: the number in the text is this int, never text from the request. Clients keeps the app from
        // ending this connection, the event scheduler or a replica's threads.
        private async Task<bool> KillAsync(string kill, int pid, string? sessionKey, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(sessionKey))
            {
                throw new ArgumentException(KeyRequired);
            }

            if (!await IsListedAsync(pid, sessionKey, ct))
            {
                return false;
            }
            try
            {
                await _connection.ExecuteAsync(MySqlCommands.Command(KillSql(kill, pid), ct: ct));
                return true;
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.NoSuchThread)
            {
                // Gone between the look and the KILL; or, on MySQL, being ended already: while the session rolls its transaction
                // back, KILL says it doesn't know it, and performance_schema still lists it (measured on 8.4).
                return await IsListedAsync(pid, sessionKey, ct);
            }
        }

        internal static string KillSql(string kill, int pid) => $"{kill} {pid.ToString(CultureInfo.InvariantCulture)};";

        private async Task<bool> IsListedAsync(int pid, string sessionKey, CancellationToken ct)
        {
            var probe = await ProbeAsync(ct);
            var row = await _connection.QuerySingleOrDefaultAsync<SessionRow>(MySqlCommands.Command($@"
SELECT p.ID AS Pid, p.USER AS UserName, p.HOST AS ClientAddress FROM {ProcessList(probe)} p WHERE p.ID = @Pid AND {Clients};",
                new { Pid = pid }, ct));
            return row is not null && SessionKey(row.Pid, row.UserName, row.ClientAddress, probe.Server) == sessionKey;
        }

        // What tells a session from another one under the same number (TerminateSession). 32 hex digits, so it fits the API's 50.
        internal static string SessionKey(long pid, string? user, string? host, string server)
        {
            var text = string.Join('\n', pid.ToString(CultureInfo.InvariantCulture), user ?? "", host ?? "", server);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16);
        }

        // What an active session waits for: an InnoDB lock (trx_state LOCK WAIT, while the process list says only "updating" or
        // "executing"), or what the server's own state names a wait: a metadata lock, a table lock, flush, commit, GET_LOCK
        // ("User lock"), SLEEP ("User sleep"). Null while it works.
        internal static string? WaitText(bool lockWait, string? state)
            => lockWait ? "InnoDB lock wait"
                : state is not null && (state.StartsWith("Waiting", StringComparison.Ordinal) || state is "User sleep" or "User lock") ? state
                : null;

        // RECORD (4999): so many locks of this kind.
        internal static string LockTypeText(string type, long locks)
            => locks > 1 ? string.Create(CultureInfo.InvariantCulture, $"{type} ({locks})") : type;

        // MariaDB names a lock's table `database`.`table`, with a backtick in a name doubled, and a partition after it in a comment:
        // `db`.`t` /* Partition `p1` */. Under ANSI_QUOTES (its own sql_mode, or another client's: InnoDB shares the list it
        // reads from) the quote is " instead (measured). Anything else is left as it is, without a database.
        private static readonly Regex LockTable = new(@"^([`""])((?:(?!\1).|\1\1)*)\1\.\1((?:(?!\1).|\1\1)*)\1", RegexOptions.CultureInvariant | RegexOptions.Singleline);

        internal static (string? Database, string? Table) SplitLockTable(string? text)
        {
            var match = text is null ? null : LockTable.Match(text);
            if (match is not { Success: true })
            {
                return (null, text);
            }
            var quote = match.Groups[1].Value;
            return (match.Groups[2].Value.Replace(quote + quote, quote, StringComparison.Ordinal),
                match.Groups[3].Value.Replace(quote + quote, quote, StringComparison.Ordinal));
        }

        private sealed class Probe
        {
            public long PerformanceSchema { get; set; }
            public long SeesLockWaits { get; set; }
            public long SeesAllAttributes { get; set; }
            public long SeesOwnAttributes { get; set; }
            public string Server { get; set; } = "";
        }

        private sealed class SessionRow
        {
            public long Pid { get; set; }
            public string? UserName { get; set; }
            public string? ClientAddress { get; set; }
            public string? Database { get; set; }
            public string? State { get; set; }
            public string? StateText { get; set; }
            public long LockWait { get; set; }
            public long? QuerySeconds { get; set; }
            public long? TransactionSeconds { get; set; }
            public string? Query { get; set; }
        }

        private sealed class WaitRow
        {
            public long Waiting { get; set; }
            public long Blocking { get; set; }
        }

        private sealed class AttributeRow
        {
            public long Pid { get; set; }
            public string? Name { get; set; }
        }

        private sealed class LockRow
        {
            public long Pid { get; set; }
            public string? UserName { get; set; }
            public string? Database { get; set; }
            public string? LockTable { get; set; }
            public string LockType { get; set; } = string.Empty;
            public string Mode { get; set; } = string.Empty;
            public long Granted { get; set; }
            public long Locks { get; set; }
            public string? Relation { get; set; }
            public string? Query { get; set; }
        }
    }
}

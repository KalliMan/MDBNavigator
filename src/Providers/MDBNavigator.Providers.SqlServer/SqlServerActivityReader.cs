using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Activity;
using Microsoft.Data.SqlClient;
using System.Globalization;

namespace MDBNavigator.Providers.SqlServer
{
    // Reads SQL Server's activity views as the connection's own login, and ends sessions with KILL. Nothing here widens
    // what that login may see or do: without the permission the server refuses, and its message goes to the user.
    // There is no Cancel (SqlServerProvider doesn't declare CancelQuery): T-SQL can't cancel another session's query.
    internal sealed class SqlServerActivityReader : IActivityReader
    {
        // Process ID ... is not an active process ID.
        private const int NoSuchSession = 6106;

        private readonly SqlConnection _connection;

        public SqlServerActivityReader(SqlConnection connection)
        {
            _connection = connection;
        }

        // A session's start, to the millisecond: with the session id, its identity (see TerminateSession).
        private const string SessionKey = "CONVERT(nvarchar(23), s.login_time, 126)";

        // For the first millisecond or two of a login SQL Server already shows its session, with the start 1900-01-01. Every
        // session has that one then, so it is nobody's key: such a session is neither listed nor ended. (The digits alone are
        // the one form of a date that no language or DATEFORMAT reads differently.)
        private const string LoggedIn = "s.login_time > '19010101'";

        // The permission that shows other sessions, null when the login has it. SQL Server 2022 split VIEW SERVER STATE;
        // HAS_PERMS_BY_NAME answers null for a permission the server doesn't know. Azure SQL Database (edition 5, not
        // tested) has no server permissions: there it is one of the database.
        private const string MissingPermissionSql = @"
SELECT CASE WHEN p.Granted = 0 THEN p.Name END
FROM (SELECT CASE WHEN SERVERPROPERTY('EngineEdition') = 5 THEN N'VIEW DATABASE STATE'
                  WHEN HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER PERFORMANCE STATE') IS NULL THEN N'VIEW SERVER STATE'
                  ELSE N'VIEW SERVER PERFORMANCE STATE' END AS Name,
             CASE WHEN SERVERPROPERTY('EngineEdition') = 5 THEN HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DATABASE STATE')
                  ELSE COALESCE(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER PERFORMANCE STATE'), HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE')) END AS Granted) p;";

        // One connection and at most one request per session, for the queries below. A session with MARS has several of both:
        // its own connection is the one without a parent, and of its requests a blocked one counts first, then the oldest.
        // Read into tables with a key, because SQL Server has no statistics for these views: joined in one query, a small
        // change made it take 10 seconds instead of 0.3 with 1,200 sessions.
        private const string RequestTables = @"
DECLARE @connections TABLE (session_id int PRIMARY KEY, address nvarchar(48), sql_handle varbinary(64));
INSERT @connections
SELECT session_id, MAX(client_net_address), MAX(most_recent_sql_handle)
FROM sys.dm_exec_connections WHERE parent_connection_id IS NULL AND session_id IS NOT NULL GROUP BY session_id;

DECLARE @requests TABLE (session_id int PRIMARY KEY, start_time datetime, command nvarchar(32), wait_type nvarchar(60),
                         sql_handle varbinary(64), start_offset int, end_offset int);
INSERT @requests
SELECT session_id, start_time, command, wait_type, sql_handle, statement_start_offset, statement_end_offset
FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY session_id ORDER BY CASE WHEN blocking_session_id <> 0 THEN 0 ELSE 1 END, start_time) AS number
      FROM sys.dm_exec_requests) r
WHERE number = 1;
";

        // The running statement, or the last batch of a session that runs nothing. The offsets count bytes, two per character.
        // A statement that holds a password (CREATE LOGIN) usually has no text: SQL Server hides it, but not inside EXEC ('...').
        private static string QueryText(int maxLength) => $@"
LEFT(CASE WHEN r.session_id IS NULL THEN q.text
          ELSE SUBSTRING(q.text, r.start_offset / 2 + 1, CASE WHEN r.end_offset > 0 THEN (r.end_offset - r.start_offset) / 2 + 1 ELSE {maxLength} END) END, {maxLength})";

        // User sessions only, never this connection's own. The active ones first, then those that hold a transaction open,
        // so the limit cuts idle ones.
        // - Blockers come from the waiting tasks, not from the request: a parallel query's request says only that it waits
        //   for its own threads. -4 and -5 are latches without a known owner, gone in a moment. For -2 and -3 see WaitText.
        //   Blockers() sorts them, because WITHIN GROUP doesn't exist in a database of compatibility level 100.
        // - A session that was killed while it ran nothing shows only in sysprocesses that it is still rolling back. Until it
        //   is done, dm_tran_session_transactions makes everyone who reads it wait, so the list then has no transaction times.
        // - Times are local to the server and without an offset, so they are compared there, with its own clock.
        // - The sessions are read first. When an id changes hands before the rest is read, the row has the old session's key
        //   with the new one's query, and ending it is refused; the other way round would end the new one.
        internal static readonly string SessionsSql = $@"
SET NOCOUNT ON;
DECLARE @sessions TABLE (session_id int PRIMARY KEY, session_key nvarchar(23), database_id int, user_name nvarchar(128), program_name nvarchar(128),
                         open_transactions int, last_start datetime);
INSERT @sessions
SELECT s.session_id, {SessionKey}, s.database_id, s.original_login_name, s.program_name, s.open_transaction_count, NULLIF(s.last_request_start_time, '19000101')
FROM sys.dm_exec_sessions s WHERE s.is_user_process = 1 AND s.session_id <> @@SPID AND {LoggedIn};
{RequestTables}
DECLARE @waits TABLE (session_id int PRIMARY KEY, wait_type nvarchar(60), blockers nvarchar(max));
INSERT @waits
SELECT session_id, MIN(wait_type), STRING_AGG(CAST(blocking_session_id AS nvarchar(max)), N',')
FROM (SELECT session_id, blocking_session_id, MIN(wait_type) AS wait_type FROM sys.dm_os_waiting_tasks
      WHERE blocking_session_id NOT IN (0, -4, -5) AND blocking_session_id <> session_id GROUP BY session_id, blocking_session_id) w
GROUP BY session_id;

DECLARE @rollingBack TABLE (session_id int PRIMARY KEY);
INSERT @rollingBack
SELECT spid FROM sys.sysprocesses WHERE status = N'rollback'
UNION SELECT session_id FROM @requests WHERE command = N'KILLED/ROLLBACK';

DECLARE @transactions TABLE (session_id int PRIMARY KEY, begin_time datetime);
IF NOT EXISTS (SELECT 1 FROM @rollingBack WHERE session_id NOT IN (SELECT session_id FROM @requests))
    INSERT @transactions
    SELECT s.session_id, MIN(a.transaction_begin_time)
    FROM sys.dm_tran_session_transactions s JOIN sys.dm_tran_active_transactions a ON a.transaction_id = s.transaction_id
    GROUP BY s.session_id;

SELECT x.Pid, x.SessionKey, x.[Database], x.UserName, x.ApplicationName, x.ClientAddress, x.State, x.WaitType, x.Blockers,
       DATEDIFF_BIG(SECOND, x.QueryStart, GETDATE()) AS QuerySeconds, DATEDIFF_BIG(SECOND, x.TransactionStart, GETDATE()) AS TransactionSeconds,
       {QueryText(2000)} AS Query
FROM (SELECT TOP (500) s.session_id AS Pid, s.session_key AS SessionKey, DB_NAME(s.database_id) AS [Database], s.user_name AS UserName,
             s.program_name AS ApplicationName, c.address AS ClientAddress, k.State, COALESCE(w.wait_type, r.wait_type) AS WaitType, w.blockers AS Blockers,
             k.QueryStart, t.begin_time AS TransactionStart, COALESCE(r.sql_handle, c.sql_handle) AS sql_handle,
             CASE k.State WHEN N'idle' THEN 2 WHEN N'idle in transaction' THEN 1 ELSE 0 END AS StateOrder
      FROM @sessions s
      LEFT JOIN @connections c ON c.session_id = s.session_id
      LEFT JOIN @requests r ON r.session_id = s.session_id
      LEFT JOIN @waits w ON w.session_id = s.session_id
      LEFT JOIN @transactions t ON t.session_id = s.session_id
      LEFT JOIN @rollingBack b ON b.session_id = s.session_id
      CROSS APPLY (SELECT CASE WHEN b.session_id IS NOT NULL THEN N'rolling back'
                               WHEN r.session_id IS NOT NULL THEN N'active'
                               WHEN s.open_transactions > 0 THEN N'idle in transaction'
                               ELSE N'idle' END AS State,
                          COALESCE(r.start_time, s.last_start) AS QueryStart) k
      ORDER BY StateOrder, k.QueryStart, s.session_id) x
LEFT JOIN @requests r ON r.session_id = x.Pid
OUTER APPLY sys.dm_exec_sql_text(x.sql_handle) q
ORDER BY x.StateOrder, x.QueryStart, x.Pid;";

        // The tables another session is creating or changing, or waits to change (Sch-M, granted or not). Reading about such
        // a table can wait for that session, exactly when someone looks here to find out who it is: for its size, and for
        // everyone but the database's owner for its name too, even with NOLOCK. (A SELECT ... INTO holds the lock until its
        // last row is in, and an ALTER that waits for a reader holds up all who come after it.) So the queries below leave
        // these tables out, and read the others one by one, by their id (FORCE ORDER, LOOP JOIN), because a scan of
        // sys.objects would touch them all. The lock timeout is the safety net for a lock taken a moment later, as for
        // PostgreSQL. It ends with this request: the connection's next user gets a reset one.
        private const string SchemaLocks = @"
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 3000;
DECLARE @changing TABLE (object_id int PRIMARY KEY);
IF COALESCE(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER PERFORMANCE STATE'), HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE')) = 1
    INSERT @changing
    SELECT DISTINCT resource_associated_entity_id FROM sys.dm_tran_locks
    WHERE resource_type = N'OBJECT' AND resource_database_id = DB_ID() AND request_mode = N'Sch-M' AND request_session_id <> @@SPID;
";

        // One row per session, kind of lock and table, with how many there are: one insert can hold 100,000 locks, which
        // would be as many equal rows. DATABASE locks come last, because every session has one, and the limit should cut those.
        // DB_NAME waits for a session that has the whole database locked (it creates or restores it, with a large log file for
        // minutes), so such a database has no name here. The names are read in a second statement, so that the server can't
        // ask for one before it has left it out.
        private static readonly string LocksSql = $@"{SchemaLocks}
DECLARE @locks TABLE (session_id int, database_id int, type nvarchar(60), mode nvarchar(60), granted bit, object_id int, locks int);
INSERT @locks
SELECT l.session_id, l.database_id, l.type, l.mode, l.granted,
       CASE WHEN l.database_id <> DB_ID() THEN NULL
            WHEN l.type = N'OBJECT' THEN l.entity
            WHEN l.type IN (N'KEY', N'PAGE', N'RID', N'HOBT') THEN (SELECT p.object_id FROM sys.partitions p WITH (NOLOCK) WHERE p.hobt_id = l.entity) END, l.locks
FROM (SELECT request_session_id AS session_id, resource_database_id AS database_id, resource_type AS type, request_mode AS mode,
             CASE WHEN request_status = N'GRANT' THEN 1 ELSE 0 END AS granted, resource_associated_entity_id AS entity, COUNT(*) AS locks
      FROM sys.dm_tran_locks WHERE request_session_id <> @@SPID
      GROUP BY request_session_id, resource_database_id, resource_type, request_mode, CASE WHEN request_status = N'GRANT' THEN 1 ELSE 0 END, resource_associated_entity_id) l;

DECLARE @databases TABLE (database_id int PRIMARY KEY, name nvarchar(128));
INSERT @databases (database_id)
SELECT DISTINCT database_id FROM @locks
WHERE database_id NOT IN (SELECT database_id FROM @locks WHERE type = N'DATABASE' AND mode = N'X' AND granted = 1);
UPDATE @databases SET name = DB_NAME(database_id);

DECLARE @names TABLE (object_id int PRIMARY KEY, name nvarchar(257));
INSERT @names
SELECT i.object_id, s.name + N'.' + o.name
FROM (SELECT DISTINCT object_id FROM @locks
      WHERE object_id IS NOT NULL AND (IS_ROLEMEMBER(N'db_owner') = 1 OR object_id NOT IN (SELECT object_id FROM @changing))) i
JOIN sys.objects o WITH (NOLOCK) ON o.object_id = i.object_id
JOIN sys.schemas s WITH (NOLOCK) ON s.schema_id = o.schema_id
OPTION (FORCE ORDER, LOOP JOIN);
{RequestTables}
SELECT l.Pid, s.original_login_name AS UserName, d.name AS [Database], l.LockType, l.Mode, l.Granted, l.Locks, l.Relation,
       {QueryText(500)} AS Query
FROM (SELECT TOP (1000) l.session_id AS Pid, l.database_id, l.type AS LockType, l.mode AS Mode, l.granted AS Granted, SUM(l.locks) AS Locks, n.name AS Relation
      FROM @locks l LEFT JOIN @names n ON n.object_id = l.object_id
      GROUP BY l.session_id, l.database_id, l.type, l.mode, l.granted, n.name
      ORDER BY l.granted, CASE l.type WHEN N'DATABASE' THEN 1 ELSE 0 END, l.session_id, l.type, n.name, l.mode) l
LEFT JOIN sys.dm_exec_sessions s ON s.session_id = l.Pid
LEFT JOIN @databases d ON d.database_id = l.database_id
LEFT JOIN @connections c ON c.session_id = l.Pid
LEFT JOIN @requests r ON r.session_id = l.Pid
OUTER APPLY sys.dm_exec_sql_text(COALESCE(r.sql_handle, c.sql_handle)) q
ORDER BY l.Granted, CASE l.LockType WHEN N'DATABASE' THEN 1 ELSE 0 END, l.Pid, l.LockType, l.Relation, l.Mode;";

        // The tree's tables, and views with an index, which hold their rows as PostgreSQL's materialized views do. The tables
        // being changed are counted instead, as PostgreSQL's with an ACCESS EXCLUSIVE lock. Reserved space, as sp_spaceused
        // counts it: XML, spatial and full-text indexes are internal tables of their own.
        // The TOP keeps every row. Without it SQL Server measures all tables first and then picks (checked).
        private const string TableSizesSql = $@"{SchemaLocks}
DECLARE @parts TABLE (object_id int PRIMARY KEY, table_id int);
INSERT @parts
SELECT DISTINCT p.object_id, ISNULL(n.parent_id, p.object_id)
FROM sys.partitions p WITH (NOLOCK) LEFT JOIN sys.internal_tables n WITH (NOLOCK) ON n.object_id = p.object_id
WHERE p.object_id NOT IN (SELECT object_id FROM @changing) AND ISNULL(n.parent_id, 0) NOT IN (SELECT object_id FROM @changing);

DECLARE @sizes TABLE (table_id int PRIMARY KEY, row_count bigint, table_pages bigint, pages bigint);
INSERT @sizes
SELECT a.table_id, SUM(CASE WHEN a.object_id = a.table_id AND p.index_id IN (0, 1) THEN p.row_count END),
       SUM(CASE WHEN a.object_id = a.table_id AND p.index_id IN (0, 1) THEN p.reserved_page_count ELSE 0 END), SUM(p.reserved_page_count)
FROM @parts a
CROSS APPLY (SELECT TOP (2147483647) s.index_id, s.row_count, s.reserved_page_count
             FROM sys.dm_db_partition_stats s WITH (NOLOCK) WHERE s.object_id = a.object_id) p
GROUP BY a.table_id
OPTION (FORCE ORDER, LOOP JOIN);

SELECT TOP (200) s.name AS [Schema], o.name AS Name, z.row_count AS EstimatedRows, z.table_pages * 8192 AS TableBytes,
       (z.pages - z.table_pages) * 8192 AS IndexBytes, z.pages * 8192 AS TotalBytes
FROM @sizes z
JOIN sys.objects o WITH (NOLOCK) ON o.object_id = z.table_id AND o.type IN ('U', 'V')
JOIN sys.schemas s WITH (NOLOCK) ON s.schema_id = o.schema_id
WHERE {SqlServerSchemaReader.UserObjects}
ORDER BY z.pages DESC, s.name, o.name
OPTION (FORCE ORDER, LOOP JOIN);

SELECT COUNT(DISTINCT object_id) FROM sys.partitions WITH (NOLOCK) WHERE index_id IN (0, 1) AND object_id IN (SELECT object_id FROM @changing);";

        public async Task<ServerSessions> GetSessions(CancellationToken ct = default)
        {
            // Without the permission most of these views refuse, and the session list holds only this connection's own
            // session, which is left out: there is nothing to read.
            var missing = await _connection.ExecuteScalarAsync<string?>(SqlServerCommands.Command(MissingPermissionSql, ct: ct));
            if (missing is not null)
            {
                return new ServerSessions { Sessions = [], MissingPermission = missing };
            }

            var rows = await _connection.QueryAsync<SessionRow>(SqlServerCommands.Command(SessionsSql, ct: ct));
            return new ServerSessions
            {
                Sessions = rows.Select(r => new ServerSession
                {
                    Pid = r.Pid,
                    SessionKey = r.SessionKey,
                    Database = r.Database,
                    UserName = r.UserName,
                    ApplicationName = r.ApplicationName,
                    ClientAddress = r.ClientAddress,
                    State = r.State,
                    WaitEvent = WaitText(r.WaitType, r.Blockers),
                    QuerySeconds = r.QuerySeconds,
                    TransactionSeconds = r.TransactionSeconds,
                    Query = r.Query,
                    BlockedBy = Blockers(r.Blockers).Where(id => id > 0).ToList()
                }).ToList()
            };
        }

        public async Task<ServerLocks> GetLocks(CancellationToken ct = default)
        {
            var rows = await _connection.QueryAsync<LockRow>(SqlServerCommands.Command(LocksSql, ct: ct));
            var locks = rows.Select(r => new ServerLock
            {
                Pid = r.Pid,
                UserName = r.UserName,
                Database = r.Database,
                LockType = LockTypeText(r.LockType, r.Locks),
                Mode = r.Mode,
                Granted = r.Granted,
                Relation = r.Relation,
                Query = r.Query
            }).ToList();
            return new ServerLocks { Locks = locks };
        }

        public async Task<TableSizes> GetTableSizes(CancellationToken ct = default)
        {
            using var multi = await _connection.QueryMultipleAsync(SqlServerCommands.Command(TableSizesSql, ct: ct));
            return new TableSizes
            {
                Tables = (await multi.ReadAsync<TableSize>()).ToList(),
                LockedTables = await multi.ReadSingleAsync<int>()
            };
        }

        public Task<bool> CancelQuery(int pid, string? sessionKey, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.CancelQuery);

        // SQL Server gives a closed session's id to the next one that connects, often within milliseconds, and KILL knows
        // only the id. So the session must also have the start the user saw in the list: another one under the same id is
        // left alone, and so is a pooled connection that has begun to work for someone else since (SQL Server starts its
        // session anew). The check and the KILL are in one batch, so that nothing but the time between two of its
        // statements is left for a session to take the id; KILL itself can't be given a condition.
        // KILL takes no parameter. The id in the text is this int, never text from the request; the where clause also keeps
        // the app from ending a system session or itself.
        // KILL only asks. The short wait is for the list the UI loads next: by then an idle session is gone, and one with a
        // transaction says that it is rolling back.
        internal static string TerminateSql(int pid)
        {
            var id = pid.ToString(CultureInfo.InvariantCulture);
            return $@"
SET NOCOUNT ON;
IF EXISTS (SELECT 1 FROM sys.dm_exec_sessions s
           WHERE s.session_id = {id} AND s.is_user_process = 1 AND s.session_id <> @@SPID AND {LoggedIn} AND {SessionKey} = @SessionKey)
BEGIN
    KILL {id};
    WAITFOR DELAY '00:00:00.1';
    SELECT CAST(1 AS bit);
END
ELSE
    SELECT CAST(0 AS bit);";
        }

        public async Task<bool> TerminateSession(int pid, string? sessionKey, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(sessionKey))
            {
                throw new ArgumentException("SessionKey is required: SQL Server gives a closed session's number to a new one. Take it from the session list.");
            }

            try
            {
                return await _connection.ExecuteScalarAsync<bool>(SqlServerCommands.Command(TerminateSql(pid), new { SessionKey = sessionKey }, ct));
            }
            catch (SqlException ex) when (ex.Number == NoSuchSession)
            {
                // It ended between the check and the KILL.
                return false;
            }
        }

        // In order of their number.
        internal static IEnumerable<int> Blockers(string? text)
            => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(id => int.Parse(id, CultureInfo.InvariantCulture)).Order();

        // SQL Server's wait type (LCK_M_X, WRITELOG, ...). Two blockers are no sessions, so BlockedBy can't name them.
        internal static string? WaitText(string? waitType, string? blockers)
            => Blockers(blockers).Min(id => (int?)id) switch
            {
                -2 => $"{waitType} (held by an orphaned distributed transaction)",
                -3 => $"{waitType} (held by a transaction that waits for recovery)",
                _ => waitType
            };

        // KEY (4999): so many locks of this kind.
        internal static string LockTypeText(string type, long locks)
            => locks > 1 ? string.Create(CultureInfo.InvariantCulture, $"{type} ({locks})") : type;

        private sealed class SessionRow
        {
            public int Pid { get; set; }
            public string? SessionKey { get; set; }
            public string? Database { get; set; }
            public string? UserName { get; set; }
            public string? ApplicationName { get; set; }
            public string? ClientAddress { get; set; }
            public string? State { get; set; }
            public string? WaitType { get; set; }
            public string? Blockers { get; set; }
            public long? QuerySeconds { get; set; }
            public long? TransactionSeconds { get; set; }
            public string? Query { get; set; }
        }

        private sealed class LockRow
        {
            public int Pid { get; set; }
            public string? UserName { get; set; }
            public string? Database { get; set; }
            public string LockType { get; set; } = string.Empty;
            public string Mode { get; set; } = string.Empty;
            public bool Granted { get; set; }
            public long Locks { get; set; }
            public string? Relation { get; set; }
            public string? Query { get; set; }
        }
    }
}

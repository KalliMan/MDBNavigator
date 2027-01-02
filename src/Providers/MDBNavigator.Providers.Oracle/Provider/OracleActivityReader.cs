using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Activity;
using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Data.Common;
using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // Reads the server's sessions, locks and table sizes as the connection's own user, and stops a session with ALTER SYSTEM. Nothing here
    // widens what that user may see or do. Only views that need no paid pack (spec, decision 13; OracleForbiddenViewsTests).
    internal sealed class OracleActivityReader : IActivityReader
    {
        // What an administrator gives a user who should see the server's sessions. The four views alone are enough too (docs/api.md, "Oracle").
        internal const string SeesSessions = "SELECT_CATALOG_ROLE";

        internal const string NeedsCatalog = "The server shows this user no sessions and locks. To see them, the user needs the role " + SeesSessions + ".";
        internal const string NeedsAlterSystem = "Oracle refused: to cancel a query or end a session, the user needs the right ALTER SYSTEM.";
        internal const string KeyRequired = "SessionKey is required: a session's number is given to another one when it ends. Take it from the session list.";
        internal const string OtherServer = "This request reached another server, or another instance of the cluster, than the one the list came from. "
            + "Nothing was stopped. Refresh the list and try again.";

        // The app's limits, as the other servers'.
        private const int MaxSessions = 500;
        private const int QueryLength = 2000;

        // Oracle's numbers.
        private const int NoSuchSession = 26;
        private const int OtherSerial = 30;
        // The session was told to end and does so by itself: with a long rollback, or when it next looks.
        private const int MarkedForKill = 31;
        private const int StatementNotRunning = 866;
        private const int NoRight = 1031;

        private const string Session = "V_$SESSION";
        private const string Transaction = "V_$TRANSACTION";
        private const string Lock = "V_$LOCK";
        private const string Sql = "V_$SQL";
        private const string Segments = "DBA_SEGMENTS";
        private const string Objects = "DBA_OBJECTS";

        private readonly OracleConnection _connection;
        private readonly string _schema;
        private readonly OracleSession _session;

        internal OracleActivityReader(OracleConnection connection, string schema, OracleSession session)
        {
            _connection = connection;
            _schema = schema;
            _session = session;
        }

        // Which of these the user may read, also through a role: ALL_OBJECTS lists only those.
        private async Task<HashSet<string>> ReadableAsync(CancellationToken ct)
            => (await _connection.QueryAsync<string>(OracleCommands.Command(@"
SELECT object_name FROM sys.all_objects WHERE owner = 'SYS' AND object_name IN :names",
                new { names = new[] { Session, Transaction, Lock, Sql, Segments, Objects } }, ct))).ToHashSet(StringComparer.Ordinal);

        // A session has the roles its user had at sign-in, and the pool would keep it as long as this view is refreshed: a role that an
        // administrator has just given would never count (tried). So with a role that isn't on, the next request signs in again.
        // USER_ROLE_PRIVS has only the roles given to the user; one given to a role of theirs is in ROLE_ROLE_PRIVS.
        private async Task ForgetOldRolesAsync(CancellationToken ct)
        {
            if (await _connection.ExecuteScalarAsync<int>(OracleCommands.Command(@"
SELECT COUNT(*) FROM (SELECT granted_role FROM sys.user_role_privs WHERE default_role = 'YES'
                      UNION ALL SELECT granted_role FROM sys.role_role_privs WHERE role IN (SELECT role FROM sys.session_roles)) r
WHERE NOT EXISTS (SELECT 1 FROM sys.session_roles s WHERE s.role = r.granted_role)", ct: ct)) > 0)
            {
                OracleConnection.ClearPool(_connection);
            }
        }

        // The name of this connection's instance when the server is a cluster, else null. V$SESSION and V$LOCK show one instance. Everybody may
        // ask this package, unless an administrator took it away: then nothing is said. (Not tried on a cluster.)
        private async Task<string?> InstanceAsync(CancellationToken ct)
        {
            await using var command = _connection.CreateCommand();
            command.CommandTimeout = OracleCommands.TimeoutSeconds;
            command.CommandText = "declare is_one boolean := false; begin "
                + "begin execute immediate 'begin :1 := sys.dbms_utility.is_cluster_database; end;' using out is_one; exception when others then null; end; "
                + "if is_one then :instance := sys_context('USERENV', 'INSTANCE_NAME'); end if; end;";
            var instance = command.Parameters.Add("instance", OracleDbType.Varchar2, 512, null, ParameterDirection.Output);
            await command.ExecuteNonQueryAsync(ct);
            return instance.Value is global::Oracle.ManagedDataAccess.Types.OracleString { IsNull: false } name ? name.Value : null;
        }

        // Client sessions only, never this connection's own.
        private const string Clients = "s.type = 'USER' AND s.sid <> TO_NUMBER(SYS_CONTEXT('USERENV', 'SID'))";

        // The statement a session runs, or ran last. V$SQL has one row for each of its plans, all with the same text. 4,000 bytes is the
        // longest text a query can give, and a character has up to four, hence the pieces. Not with DBMS_LOB.SUBSTR: on this view that is an
        // ORA-00600 in the root container (tried on 23). The second piece starts where the first one ended, because SUBSTR counts an emoji as
        // two and gives an error for a place inside one (ORA-22831): that one statement would break the list for everybody (tried).
        private const string TextOf = @"
OUTER APPLY (SELECT TO_CHAR(SUBSTR(q.sql_fulltext, 1, 1000)) AS first_part,
                    TO_CHAR(SUBSTR(q.sql_fulltext, LENGTH2(TO_CHAR(SUBSTR(q.sql_fulltext, 1, 1000))) + 1, 1000)) AS second_part
             FROM sys.v_$sql q WHERE q.sql_id = x.sql_id AND ROWNUM = 1) q";

        // - Active ones and those being ended first, then those in a transaction, so the limit cuts idle ones; the longest-running first.
        // - SQL_EXEC_START is empty until the statement has begun (it waits for a table's lock); then the time since the session became active.
        // - A session that reads a result in pieces is INACTIVE and keeps the statement's id: the text is that statement's, so the time is too.
        // - EVENT is what the session waited for last, also while it works: STATE tells. An idle one waits for its client.
        // - One blocker each, though a table's lock can have several holders: when that one is gone the next shows.
        // - Of a blocker on another instance of a cluster the number would name a session here, and a process of the server's own (the log
        //   writer) can't be ended: neither is named.
        internal static readonly string SessionsSql = $@"
SELECT x.sid AS ""Pid"", x.serial# AS ""Serial"", x.logon AS ""Logon"", x.schemaname AS ""Database"", x.username AS ""UserName"",
       x.application AS ""ApplicationName"", x.machine AS ""ClientAddress"", x.status AS ""Status"", x.has_transaction AS ""HasTransaction"", x.wait_event AS ""WaitEvent"",
       x.blocker AS ""Blocker"", x.query_seconds AS ""QuerySeconds"", x.transaction_seconds AS ""TransactionSeconds"",
       q.first_part AS ""QueryStart"", q.second_part AS ""QueryRest""
FROM (SELECT y.*, ROWNUM AS place
      FROM (SELECT s.sid, s.serial#, {Logon} AS logon, s.schemaname, s.username, NVL(s.module, s.program) AS application, s.machine,
                   s.status, CASE WHEN t.addr IS NOT NULL THEN 1 ELSE 0 END AS has_transaction,
                   CASE WHEN s.status = 'ACTIVE' AND s.state = 'WAITING' THEN s.event END AS wait_event,
                   CASE WHEN s.blocking_session_status = 'VALID' AND s.blocking_instance = TO_NUMBER(SYS_CONTEXT('USERENV', 'INSTANCE'))
                        THEN (SELECT b.sid FROM sys.v_$session b WHERE b.sid = s.blocking_session AND b.type = 'USER') END AS blocker,
                   GREATEST(0, CASE WHEN s.status = 'ACTIVE' OR s.sql_id IS NOT NULL THEN NVL(ROUND((SYSDATE - s.sql_exec_start) * 86400), s.last_call_et)
                                    ELSE NVL(ROUND((SYSDATE - s.prev_exec_start) * 86400), s.last_call_et) END) AS query_seconds,
                   GREATEST(0, ROUND((SYSDATE - t.start_date) * 86400)) AS transaction_seconds,
                   NVL(s.sql_id, s.prev_sql_id) AS sql_id
            FROM sys.v_$session s LEFT JOIN sys.v_$transaction t ON t.addr = s.taddr
            WHERE {Clients}
            ORDER BY CASE WHEN s.status IN ('ACTIVE', 'KILLED') THEN 0 WHEN t.addr IS NOT NULL THEN 1 ELSE 2 END, query_seconds DESC, s.sid) y
      WHERE ROWNUM <= {MaxSessions}) x{TextOf}
ORDER BY x.place";

        // To the second, in the server's own time: part of the session's key.
        private const string Logon = "TO_CHAR(s.logon_time, 'YYYYMMDDHH24MISS')";

        public async Task<ServerSessions> GetSessions(CancellationToken ct = default)
        {
            if (!(await ReadableAsync(ct)).IsSupersetOf([Session, Transaction, Sql]))
            {
                await ForgetOldRolesAsync(ct);
                return new ServerSessions { Sessions = [], MissingPermission = SeesSessions };
            }

            var rows = await _connection.QueryAsync<SessionRow>(OracleCommands.Command(SessionsSql, ct: ct));
            return new ServerSessions
            {
                Sessions = rows.Select(r => new ServerSession
                {
                    Pid = r.Pid,
                    SessionKey = OracleSessionKey.Of(r.Pid, r.Serial, r.Logon, _session.Server),
                    Database = r.Database,
                    UserName = r.UserName,
                    ApplicationName = r.ApplicationName,
                    ClientAddress = r.ClientAddress,
                    State = StateOf(r.Status, r.HasTransaction == 1),
                    WaitEvent = r.WaitEvent,
                    QuerySeconds = r.QuerySeconds,
                    TransactionSeconds = r.TransactionSeconds,
                    Query = Text(r.QueryStart, r.QueryRest, QueryLength),
                    BlockedBy = r.Blocker is { } blocker ? [blocker] : []
                }).ToList(),
                Instance = await InstanceAsync(ct)
            };
        }

        // In the words of the other servers. killed: it was told to end, has nothing to undo, and its client hasn't noticed yet.
        internal static string StateOf(string? status, bool hasTransaction) => status switch
        {
            "KILLED" => hasTransaction ? "rolling back" : "killed",
            "ACTIVE" => "active",
            _ => hasTransaction ? "idle in transaction" : "idle"
        };

        // Read one by one and joined in OracleLocks: joined to the sessions in SQL it took up to 5 s, because the server has no statistics for
        // these views and guesses. RULE lets it not guess: 0.01 s instead of 0.45 (tried). A server that ignores the hint is slower, no more.
        // Each session holds a lock on the edition (AE), which says nothing and is left out.
        private const string LocksSql = @"
SELECT /*+ RULE */ sid AS ""Pid"", type AS ""Type"", id1 AS ""Id"", lmode AS ""Held"", request AS ""Wanted"", COUNT(*) AS ""Count""
FROM sys.v_$lock WHERE type <> 'AE' OR request > 0
GROUP BY sid, type, id1, lmode, request";

        // ROW_WAIT_OBJ# is the table whose row the session waits for, or waited for last. The root container lists the sessions of all, whose
        // objects have numbers of their own: only those of this one get a name.
        // The ROWNUM keeps the server from reading all of V$SQL first, which took 6 s.
        private const string LockClientsSql = $@"
SELECT x.sid AS ""Pid"", x.username AS ""UserName"", x.row_object AS ""RowObject"", x.is_here AS ""IsHere"", q.first_part AS ""Query""
FROM (SELECT s.sid, s.username, s.row_wait_obj# AS row_object, NVL(s.sql_id, s.prev_sql_id) AS sql_id,
             CASE WHEN s.con_id = TO_NUMBER(SYS_CONTEXT('USERENV', 'CON_ID')) THEN 1 ELSE 0 END AS is_here
      FROM sys.v_$session s WHERE {Clients} AND ROWNUM <= 100000) x{TextOf}";

        public async Task<ServerLocks> GetLocks(CancellationToken ct = default)
        {
            var readable = await ReadableAsync(ct);
            if (!readable.IsSupersetOf([Session, Lock, Sql]))
            {
                await ForgetOldRolesAsync(ct);
                throw new OracleDatabaseException(NeedsCatalog, NoRight);
            }

            var held = (await _connection.QueryAsync<OracleLocks.Row>(OracleCommands.Command(LocksSql, ct: ct))).ToList();
            var clients = (await _connection.QueryAsync<OracleLocks.Client>(OracleCommands.Command(LockClientsSql, ct: ct))).ToList();
            var found = OracleLocks.Find(held, clients);
            var ids = found.Select(one => one.ObjectId).OfType<long>().Distinct().ToList();
            List<OracleLocks.NamedObject> objects = [];
            if (ids.Count > 0)
            {
                // Filled up to one of three lengths, as for the diagram: the server parses the query anew for each length.
                var length = ids.Count <= 10 ? 10 : ids.Count <= 100 ? 100 : OracleLocks.MaxLocks;
                objects = (await _connection.QueryAsync<OracleLocks.NamedObject>(OracleCommands.Command($@"
SELECT object_id AS ""Id"", owner AS ""Owner"", object_name AS ""Name""
FROM sys.{(readable.Contains(Objects) ? "dba_objects" : "all_objects")} WHERE object_id IN :ids",
                    new { ids = ids.Concat(Enumerable.Repeat(ids[0], length - ids.Count)) }, ct))).ToList();
            }
            return new ServerLocks { Locks = OracleLocks.Build(found, objects), Instance = await InstanceAsync(ct) };
        }

        // The tables and materialized views of the tree, and everything that is stored for them under other names (OracleTableSizes). One query
        // for each view: joined, they depend on how well the server guesses. 1,200 tables with 6,000 segments took about a second.
        // None of them waits for a table that another session is making or changing.
        public async Task<TableSizes> GetTableSizes(CancellationToken ct = default)
        {
            var names = new { owner_name = _schema };
            async Task<List<T>> ReadAsync<T>(string sql, object? parameters = null)
                => (await _connection.QueryAsync<T>(OracleCommands.Command(sql, parameters ?? names, ct))).ToList();

            // A table in a cluster has no blocks of its own: ALL_TABLES gives it the cluster's, which would count once for each table in it.
            var tables = await ReadAsync<OracleTableSizes.Table>(@"
SELECT table_name AS ""Name"", num_rows AS ""Rows"", CASE WHEN cluster_name IS NULL THEN blocks END AS ""Blocks"", iot_type AS ""IotType"", iot_name AS ""IotName"", tablespace_name AS ""Tablespace"",
       CASE WHEN temporary = 'N' AND external = 'NO' THEN 1 ELSE 0 END AS ""TakesSpace"",
       CASE WHEN nested = 'NO' AND secondary = 'N' AND (iot_type IS NULL OR iot_type = 'IOT') THEN 1 ELSE 0 END AS ""Listed""
FROM sys.all_tables WHERE owner = :owner_name AND dropped = 'NO'");
            var views = await ReadAsync<OracleTableSizes.Part>(@"
SELECT container_name AS ""Name"", mview_name AS ""Table"" FROM sys.all_mviews WHERE owner = :owner_name");
            var nested = await ReadAsync<OracleTableSizes.Part>(@"
SELECT table_name AS ""Name"", parent_table_name AS ""Table"" FROM sys.all_nested_tables WHERE owner = :owner_name");
            var indexes = await ReadAsync<OracleTableSizes.Index>(@"
SELECT owner AS ""Owner"", index_name AS ""Name"", table_name AS ""Table"", index_type AS ""Type"", leaf_blocks AS ""Blocks"", tablespace_name AS ""Tablespace""
FROM sys.all_indexes WHERE table_owner = :owner_name");

            // Everybody sees the sizes of what they own themselves.
            var isOwn = await _connection.ExecuteScalarAsync<int>(OracleCommands.Command(
                "SELECT COUNT(*) FROM sys.dual WHERE SYS_CONTEXT('USERENV', 'SESSION_USER') = :owner_name", names, ct)) > 0;
            if (!isOwn && !(await ReadableAsync(ct)).Contains(Segments))
            {
                await ForgetOldRolesAsync(ct);
                var blockSizes = await ReadAsync<OracleTableSizes.Tablespace>("SELECT tablespace_name AS \"Name\", block_size AS \"BlockSize\" FROM sys.user_tablespaces", new { });
                return OracleTableSizes.Estimate(_schema, tables, views, nested, indexes, blockSizes);
            }

            var lobs = await ReadAsync<OracleTableSizes.Lob>(@"
SELECT table_name AS ""Table"", segment_name AS ""Name"", index_name AS ""IndexName"" FROM sys.all_lobs WHERE owner = :owner_name");
            var segments = await ReadAsync<OracleTableSizes.Segment>(isOwn
                ? SegmentsSql(":owner_name", "sys.user_segments", "segment_name IS NOT NULL")
                : SegmentsSql("owner", "sys.dba_segments", "owner = :owner_name"));
            // An index can belong to somebody else. Of the user's own tables it then isn't counted without the right to DBA_SEGMENTS.
            var others = indexes.Select(index => index.Owner).Where(owner => owner != _schema).Distinct(StringComparer.Ordinal).Take(1000).ToList();
            if (others.Count > 0 && (!isOwn || (await ReadableAsync(ct)).Contains(Segments)))
            {
                segments.AddRange(await ReadAsync<OracleTableSizes.Segment>(
                    SegmentsSql("owner", "sys.dba_segments", "owner IN :owners AND segment_type LIKE 'INDEX%'"), new { owners = others }));
            }
            return OracleTableSizes.Measure(_schema, tables, views, nested, indexes, lobs, segments);
        }

        // A partitioned table has a segment for each partition. An index of a partitioned large value is an INDEX PARTITION, not a LOBINDEX.
        private static string SegmentsSql(string owner, string view, string condition) => $@"
SELECT owner AS ""Owner"", name AS ""Name"", kind AS ""Kind"", SUM(bytes) AS ""Bytes""
FROM (SELECT {owner} AS owner, segment_name AS name, bytes,
             CASE WHEN segment_type LIKE 'INDEX%' OR segment_type = 'LOBINDEX' THEN 'INDEX' WHEN segment_type LIKE 'LOB%' THEN 'LOB' ELSE 'TABLE' END AS kind
      FROM {view} WHERE {condition})
GROUP BY owner, name, kind";

        internal enum CancelStep
        {
            // The session runs nothing, or is being ended.
            Nothing,
            LookAgain,
            TheStatement,
            WhateverItRuns
        }

        // A session that runs nothing would fail with its next statement: Oracle keeps the request until then (tried). So only the statement that
        // it runs right now is cancelled, by its SQL_ID; the server refuses when it is over. Between two statements, and while it commits, an
        // active session has no SQL_ID: then the app looks again, because a request without one could hit what comes next (tried). Only a session
        // that was busy at every look is cancelled without it.
        internal static CancelStep NextStep(string? status, string? sqlId, bool isLastTry)
            => status != "ACTIVE" ? CancelStep.Nothing : isLastTry ? CancelStep.WhateverItRuns : sqlId is null ? CancelStep.LookAgain : CancelStep.TheStatement;

        // A session that needs nothing any more counts as done: true.
        public async Task<bool> CancelQuery(int pid, string? sessionKey, CancellationToken ct = default)
        {
            const int tries = 6;
            for (var attempt = 1; ; attempt++)
            {
                if (await FindAsync(pid, sessionKey, ct) is not { } found)
                {
                    return false;
                }
                var step = NextStep(found.Status, found.SqlId, attempt == tries);
                if (step == CancelStep.Nothing)
                {
                    return true;
                }
                if (step == CancelStep.LookAgain)
                {
                    await Task.Delay(5, ct);
                    continue;
                }
                try
                {
                    await _connection.ExecuteAsync(OracleCommands.Command(
                        CancelSql(found.Pid, found.Serial, step == CancelStep.TheStatement ? found.SqlId : null), ct: ct));
                    return true;
                }
                catch (DbException ex) when (OracleConnectErrors.NumberOf(ex) == StatementNotRunning && attempt < tries)
                {
                }
                catch (DbException ex) when (OracleConnectErrors.NumberOf(ex) is NoSuchSession or OtherSerial)
                {
                    return false;
                }
                catch (DbException ex) when (OracleConnectErrors.NumberOf(ex) == NoRight)
                {
                    throw new OracleDatabaseException(NeedsAlterSystem, NoRight);
                }
            }
        }

        // The driver closes this connection when the answer is ORA-00031 (tried), so nothing may follow on it.
        public async Task<bool> TerminateSession(int pid, string? sessionKey, CancellationToken ct = default)
        {
            if (await FindAsync(pid, sessionKey, ct) is not { } found)
            {
                return false;
            }
            try
            {
                await _connection.ExecuteAsync(OracleCommands.Command(TerminateSql(found.Pid, found.Serial), ct: ct));
                return true;
            }
            catch (DbException ex) when (OracleConnectErrors.NumberOf(ex) == MarkedForKill)
            {
                return true;
            }
            catch (DbException ex) when (OracleConnectErrors.NumberOf(ex) is NoSuchSession or OtherSerial)
            {
                return false;
            }
            catch (DbException ex) when (OracleConnectErrors.NumberOf(ex) == NoRight)
            {
                throw new OracleDatabaseException(NeedsAlterSystem, NoRight);
            }
        }

        // ALTER SYSTEM takes no parameters: the numbers are the server's own, and the statement's id has only letters and digits. With the serial
        // number, no other session can be hit that gets this number between the look and the statement.
        internal static string CancelSql(int pid, long serial, string? sqlId)
            => string.Create(CultureInfo.InvariantCulture, $"alter system cancel sql '{pid}, {serial}{(sqlId is not null && sqlId.All(char.IsAsciiLetterOrDigit) ? ", " + sqlId : "")}'");

        // IMMEDIATE: the session's process is ended, whatever it waits for, and the client hears of it at once.
        internal static string TerminateSql(int pid, long serial)
            => string.Create(CultureInfo.InvariantCulture, $"alter system kill session '{pid},{serial}' immediate");

        // The session, when it is still the one of the list; null when it has ended. On this connection, so what follows reaches the same server.
        private async Task<FoundRow?> FindAsync(int pid, string? sessionKey, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(sessionKey))
            {
                throw new ArgumentException(KeyRequired);
            }
            if (!OracleSessionKey.IsOf(sessionKey, _session.Server))
            {
                throw new OracleDatabaseException(OtherServer, 0);
            }
            if (!(await ReadableAsync(ct)).Contains(Session))
            {
                await ForgetOldRolesAsync(ct);
                throw new OracleDatabaseException(NeedsCatalog, NoRight);
            }
            var found = await _connection.QuerySingleOrDefaultAsync<FoundRow>(OracleCommands.Command($@"
SELECT s.sid AS ""Pid"", s.serial# AS ""Serial"", {Logon} AS ""Logon"", s.status AS ""Status"", s.sql_id AS ""SqlId""
FROM sys.v_$session s WHERE s.sid = :pid AND {Clients}", new { pid }, ct));
            return found is not null && OracleSessionKey.Of(found.Pid, found.Serial, found.Logon, _session.Server) == sessionKey ? found : null;
        }

        // The pieces of TextOf. Not cut inside an emoji, which is two characters here.
        internal static string? Text(string? first, string? second, int maxLength)
        {
            var text = first + second;
            return text.Length == 0 ? null : text.Length <= maxLength ? text : text[..(char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength)];
        }

        private sealed class SessionRow
        {
            public int Pid { get; set; }
            public long Serial { get; set; }
            public string Logon { get; set; } = "";
            public string? Database { get; set; }
            public string? UserName { get; set; }
            public string? ApplicationName { get; set; }
            public string? ClientAddress { get; set; }
            public string? Status { get; set; }
            public int HasTransaction { get; set; }
            public string? WaitEvent { get; set; }
            public int? Blocker { get; set; }
            public long? QuerySeconds { get; set; }
            public long? TransactionSeconds { get; set; }
            public string? QueryStart { get; set; }
            public string? QueryRest { get; set; }
        }

        private sealed class FoundRow
        {
            public int Pid { get; set; }
            public long Serial { get; set; }
            public string Logon { get; set; } = "";
            public string? Status { get; set; }
            public string? SqlId { get; set; }
        }
    }
}

using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Activity;
using Npgsql;

namespace MDBNavigator.Providers.PostgreSQL
{
    // Reads pg_stat_activity, pg_locks and the table sizes as the connection's own user. Nothing here widens what that
    // user may see: another user's query text comes back as "<insufficient privilege>", and a signal the user may not
    // send is refused by the server with a database error.
    internal sealed class PostgresActivityReader : IActivityReader
    {
        private readonly NpgsqlConnection _connection;

        public PostgresActivityReader(NpgsqlConnection connection)
        {
            _connection = connection;
        }

        // Only client sessions, and never this connection's own: it would always show itself running the list query.
        // pg_blocking_pids is called here only (not in the lock list): it can be slow on a busy server, and the limit
        // keeps the number of calls down. Columns are aliased without underscores so Dapper maps them by name.
        private const string SessionsSql = @"
select a.pid, a.datname as database, a.usename as username, a.application_name as applicationname,
       host(a.client_addr) as clientaddress, a.state,
       case when a.wait_event is not null then a.wait_event_type || ': ' || a.wait_event end as waitevent,
       extract(epoch from (now() - a.query_start))::bigint as queryseconds,
       extract(epoch from (now() - a.xact_start))::bigint as transactionseconds,
       left(a.query, 2000) as query,
       array_to_string(pg_catalog.pg_blocking_pids(a.pid), ',') as blockedby
from pg_catalog.pg_stat_activity a
where a.backend_type = 'client backend' and a.pid <> pg_catalog.pg_backend_pid()
order by (a.state = 'active') desc, a.query_start nulls last
limit 500;";

        private const string LocksSql = @"
select l.pid, a.usename as username, d.datname as database, l.locktype as locktype, l.mode, l.granted,
       case when l.locktype = 'relation' and d.datname = current_database()
            then (select n.nspname || '.' || c.relname
                    from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                   where c.oid = l.relation) end as relation,
       left(a.query, 500) as query
from pg_catalog.pg_locks l
left join pg_catalog.pg_database d on d.oid = l.database
left join pg_catalog.pg_stat_activity a on a.pid = l.pid
where l.pid is not null and l.pid <> pg_catalog.pg_backend_pid()
order by l.granted, l.pid, l.locktype
limit 1000;";

        // The tables to measure. The size functions take a lock on the table, so one that another session holds (or
        // waits for) ACCESS EXCLUSIVE would make the list wait for that session, exactly when someone looks here to find
        // out who holds it. Such tables are left out and counted instead.
        private const string TableFilter = @"
  c.relkind in ('r', 'm')
  and n.nspname not in ('pg_catalog', 'information_schema')
  and n.nspname not like 'pg\_toast%' and n.nspname not like 'pg\_temp%'";

        private const string ExclusivelyLocked = @"
  exists (select 1 from pg_catalog.pg_locks l
           where l.locktype = 'relation' and l.relation = c.oid
             and l.database = (select oid from pg_catalog.pg_database where datname = pg_catalog.current_database())
             and l.mode = 'AccessExclusiveLock')";

        private const string TableSizesSql = @"
select n.nspname as schema, c.relname as name,
       case when c.reltuples < 0 then null else c.reltuples::bigint end as estimatedrows,
       pg_catalog.pg_table_size(c.oid) as tablebytes,
       pg_catalog.pg_indexes_size(c.oid) as indexbytes,
       pg_catalog.pg_total_relation_size(c.oid) as totalbytes
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
where" + TableFilter + @"
  and not" + ExclusivelyLocked + @"
order by totalbytes desc
limit 200;";

        private const string LockedTablesSql = @"
select count(*)::int
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
where" + TableFilter + @"
  and" + ExclusivelyLocked + ";";

        // The where clause is the guard that keeps the app from signalling a background process or itself. The pid goes
        // in as a parameter, never into the text. No row when the pid is not another client's session.
        private const string CancelSql = @"
select pg_catalog.pg_cancel_backend(a.pid)
from pg_catalog.pg_stat_activity a
where a.pid = @pid and a.backend_type = 'client backend' and a.pid <> pg_catalog.pg_backend_pid();";

        private const string TerminateSql = @"
select pg_catalog.pg_terminate_backend(a.pid)
from pg_catalog.pg_stat_activity a
where a.pid = @pid and a.backend_type = 'client backend' and a.pid <> pg_catalog.pg_backend_pid();";

        public async Task<ServerSessions> GetSessions(CancellationToken ct = default)
        {
            var rows = await _connection.QueryAsync<SessionRow>(PostgresCommands.Command(SessionsSql, ct: ct));
            var sessions = rows.Select(r => new ServerSession
            {
                Pid = r.Pid,
                Database = r.Database,
                UserName = r.UserName,
                ApplicationName = r.ApplicationName,
                ClientAddress = r.ClientAddress,
                State = r.State,
                WaitEvent = r.WaitEvent,
                QuerySeconds = r.QuerySeconds,
                TransactionSeconds = r.TransactionSeconds,
                Query = r.Query,
                BlockedBy = SplitPids(r.BlockedBy)
            }).ToList();
            return new ServerSessions { Sessions = sessions };
        }

        public async Task<ServerLocks> GetLocks(CancellationToken ct = default)
        {
            var rows = await _connection.QueryAsync<LockRow>(PostgresCommands.Command(LocksSql, ct: ct));
            var locks = rows.Select(r => new ServerLock
            {
                Pid = r.Pid,
                UserName = r.UserName,
                Database = r.Database,
                LockType = r.LockType,
                Mode = r.Mode,
                Granted = r.Granted,
                Relation = r.Relation,
                Query = r.Query
            }).ToList();
            return new ServerLocks { Locks = locks };
        }

        public async Task<TableSizes> GetTableSizes(CancellationToken ct = default)
        {
            // A lock timeout is the safety net for a lock taken between the check in the query and the size functions.
            // It is set inside a transaction (set local), so it ends with it and can't stay on a pooled connection.
            await using var transaction = await _connection.BeginTransactionAsync(ct);
            await _connection.ExecuteAsync(PostgresCommands.Command("set local lock_timeout = '3s';", ct: ct, transaction: transaction));
            var rows = await _connection.QueryAsync<TableSizeRow>(PostgresCommands.Command(TableSizesSql, ct: ct, transaction: transaction));
            var locked = await _connection.ExecuteScalarAsync<int>(PostgresCommands.Command(LockedTablesSql, ct: ct, transaction: transaction));
            await transaction.CommitAsync(ct);
            return new TableSizes
            {
                Tables = rows.Select(r => new TableSize
                {
                    Schema = r.Schema,
                    Name = r.Name,
                    EstimatedRows = r.EstimatedRows,
                    TableBytes = r.TableBytes,
                    IndexBytes = r.IndexBytes,
                    TotalBytes = r.TotalBytes
                }).ToList(),
                LockedTables = locked
            };
        }

        // The pid alone: PostgreSQL's sessions have no SessionKey.
        public Task<bool> CancelQuery(int pid, string? sessionKey, CancellationToken ct = default) => Signal(CancelSql, pid, ct);

        // The pid alone, as the server's own function takes it: PostgreSQL's sessions have no SessionKey.
        public Task<bool> TerminateSession(int pid, string? sessionKey, CancellationToken ct = default) => Signal(TerminateSql, pid, ct);

        // False when no row came back (the session had gone, or it is not a client session of another connection).
        private async Task<bool> Signal(string sql, int pid, CancellationToken ct)
            => await _connection.QueryFirstOrDefaultAsync<bool?>(PostgresCommands.Command(sql, new { pid }, ct)) ?? false;

        // pg_blocking_pids gives "123,456", or empty text for a session that waits for nobody.
        private static IReadOnlyList<int> SplitPids(string? text)
            => string.IsNullOrEmpty(text)
                ? Array.Empty<int>()
                : text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();

        private sealed class SessionRow
        {
            public int Pid { get; set; }
            public string? Database { get; set; }
            public string? UserName { get; set; }
            public string? ApplicationName { get; set; }
            public string? ClientAddress { get; set; }
            public string? State { get; set; }
            public string? WaitEvent { get; set; }
            public long? QuerySeconds { get; set; }
            public long? TransactionSeconds { get; set; }
            public string? Query { get; set; }
            public string? BlockedBy { get; set; }
        }

        private sealed class LockRow
        {
            public int Pid { get; set; }
            public string? UserName { get; set; }
            public string? Database { get; set; }
            public string LockType { get; set; } = string.Empty;
            public string Mode { get; set; } = string.Empty;
            public bool Granted { get; set; }
            public string? Relation { get; set; }
            public string? Query { get; set; }
        }

        private sealed class TableSizeRow
        {
            public string Schema { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public long? EstimatedRows { get; set; }
            public long TableBytes { get; set; }
            public long IndexBytes { get; set; }
            public long TotalBytes { get; set; }
        }
    }
}

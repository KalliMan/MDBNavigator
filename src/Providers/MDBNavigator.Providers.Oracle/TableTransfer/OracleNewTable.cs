using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;
using System.Data;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // A table that is filled under a name of its own and gets its real one at the end (spec, decision 17), because Oracle can't undo a CREATE TABLE. Nothing here
    // drops a table that it didn't create: the only DROP names the random name, and only after our own CREATE TABLE was sent.
    internal sealed class OracleNewTable
    {
        private const int TimeoutSeconds = 30;
        // For the lost session, which holds the table until the server notices that it is gone.
        private const int LockWaitSeconds = 10;

        private const int NameTaken = 955;
        private const int NoSuchTable = 942;
        private const int NameTooLong = 972;
        private const int WrongSignIn = 1017;
        private const int AccountLocked = 28000;

        // Every server takes names of this many bytes.
        private const int ShortName = 30;

        // All of these have one list of names.
        internal const string KindsWithSharedNames = "'TABLE', 'VIEW', 'MATERIALIZED VIEW', 'SEQUENCE', 'SYNONYM', 'PROCEDURE', 'FUNCTION', 'PACKAGE', 'TYPE', 'OPERATOR', 'INDEXTYPE', 'ANALYTIC VIEW', 'DOMAIN'";

        private readonly OracleClient _client;
        private readonly OracleGuardedTransaction _transaction;
        private readonly string _schema;
        private readonly string _name;
        private readonly string _work;
        private bool _isSent;

        // work: "copy" or "import", for the messages.
        internal OracleNewTable(OracleClient client, OracleGuardedTransaction transaction, string name, string work)
        {
            _client = client;
            _transaction = transaction;
            _schema = client.OpenSchema;
            _name = name;
            _work = work;
        }

        // 30 characters, for servers that take no more.
        internal string TemporaryName { get; } = $"MDBNAVIGATOR_{Guid.NewGuid():N}"[..ShortName].ToUpperInvariant();

        private string Temporary => $"{OracleIdentifier.Write(_schema)}.{TemporaryName}";

        // Before anything is made: are the names possible, is the table's free, and may the user do all of it? Without the last, a user who may make a table in
        // another schema could not even remove it again.
        internal async Task CheckAsync(IEnumerable<string> columns, bool hasKey, bool hasIdentity, CancellationToken ct)
        {
            await CheckNamesAsync(_client, _transaction, _name, columns, ct);
            var rights = await RightsAsync(_client, _transaction, ct);
            var isOwn = rights.Contains("own");
            string[][] needed = isOwn
                ? [["CREATE TABLE", "CREATE ANY TABLE"], .. hasIdentity ? new[] { new[] { "CREATE SEQUENCE", "CREATE ANY SEQUENCE" } } : []]
                : [["CREATE ANY TABLE"], ["INSERT ANY TABLE"], ["ALTER ANY TABLE"], ["DROP ANY TABLE"], .. hasKey ? new[] { new[] { "CREATE ANY INDEX" } } : [],
                    .. hasIdentity ? new[] { new[] { "CREATE ANY SEQUENCE" }, new[] { "SELECT ANY SEQUENCE" }, new[] { "ALTER ANY SEQUENCE" }, new[] { "DROP ANY SEQUENCE" } } : []];
            var missing = needed.Where(either => !either.Any(rights.Contains)).Select(either => either[0]).ToList();
            if (missing.Count > 0)
            {
                throw new InvalidScriptException($"{(_work == "copy" ? "A copy" : "An import")} into a new table in {_schema} needs the right{(missing.Count == 1 ? "" : "s")} {string.Join(", ", missing)}, "
                    + "which this user doesn't have.");
            }
        }

        // Without a look at the user's rights: a script is also shown to someone who can't run it.
        internal static async Task CheckNamesAsync(OracleClient client, OracleGuardedTransaction transaction, string name, IEnumerable<string> columns, CancellationToken ct)
        {
            await CheckLengthAsync(transaction, columns.Prepend(name), ct);
            var taken = transaction.Command($"SELECT COUNT(*) FROM sys.all_objects WHERE owner = :owner_name AND object_name = :object_name AND object_type IN ({KindsWithSharedNames})", [OracleCopyCatalog.Name("owner_name", client.OpenSchema), OracleCopyCatalog.Name("object_name", name)]);
            if (await transaction.QueryAsync(taken, (_, reader) => reader.Read() ? reader.GetInt32(0) : 0, TimeoutSeconds, ct) > 0)
            {
                throw new InvalidScriptException($"Something named {name} already exists in {client.OpenSchema}. Choose another name, or add the rows to it if it is a table.");
            }
        }

        // How long a name may be depends on the server's version, its COMPATIBLE setting and its character set, so the server is asked.
        internal static async Task CheckLengthAsync(OracleGuardedTransaction transaction, IEnumerable<string> names, CancellationToken ct)
        {
            foreach (var wanted in names.Where(wanted => Encoding.UTF8.GetByteCount(wanted) > ShortName))
            {
                try
                {
                    await transaction.QueryAsync(transaction.Command($"SELECT 1 AS {OracleIdentifier.Quote(wanted)} FROM SYS.DUAL", []), (_, _) => true, TimeoutSeconds, ct);
                }
                catch (OracleStatementException ex) when (ex.Number == NameTooLong)
                {
                    throw new InvalidScriptException($"The name \"{wanted}\" is too long: Oracle takes 128 bytes, and older servers only 30. A letter such as é has two bytes, and others have more.", ex);
                }
            }
        }

        // What the session may do, by its own rights and its roles', and since 23 by rights on this schema. "own": the schema is the user's.
        internal static Task<HashSet<string>> RightsAsync(OracleClient client, OracleGuardedTransaction transaction, CancellationToken ct)
        {
            var sql = "SELECT privilege FROM sys.session_privs UNION ALL SELECT 'own' FROM sys.dual WHERE user = :owner_name"
                + (client.Server.Major >= 23 ? " UNION ALL SELECT privilege FROM sys.session_schema_privs WHERE schema = :owner_name" : "");
            return transaction.QueryAsync(transaction.Command(sql, [OracleCopyCatalog.Name("owner_name", client.OpenSchema)]), (_, reader) =>
            {
                var rights = new HashSet<string>(StringComparer.Ordinal);
                while (reader.Read())
                {
                    rights.Add(reader.GetString(0));
                }
                return rights;
            }, TimeoutSeconds, ct);
        }

        // sql: the CREATE TABLE of TemporaryName.
        internal async Task CreateAsync(string sql, CancellationToken ct)
        {
            _isSent = true;
            await _transaction.DefineAsync(sql, 0, ct);
            IsMade = true;
        }

        internal Task SetIdentityAsync(OracleIdentity identity, OracleDecimal? furthest, CancellationToken ct)
            => _transaction.DefineAsync(OracleTableCopySql.IdentityAfter(Temporary, identity, furthest), 0, ct);

        // Gives the table its name. Returns false when the name was taken meanwhile; then the caller drops the table (DropAsync). Every other end is settled here:
        // true when the table has its name, ChangesKeptException when something stayed or nobody knows, the server's own error when nothing did. Not cancellable:
        // the answer is what the user must learn.
        internal async Task<bool> PublishAsync()
        {
            try
            {
                await _transaction.DefineAsync($"ALTER TABLE {Temporary} RENAME TO {OracleIdentifier.Write(_name)}", TimeoutSeconds, CancellationToken.None);
                return true;
            }
            catch (OracleStatementException ex) when (ex.Number == NameTaken)
            {
                return false;
            }
            catch (Exception ex)
            {
                // Whether it has its name now: dropping the temporary one tells, and settles it.
                var dropped = await DropAsync();
                _isSent = false;
                var isRefusal = ex is OracleStatementException;
                switch (dropped)
                {
                    case Dropped.Yes:
                        throw;
                    // The server never answered, and the table is gone from its temporary name: the rename was done.
                    case Dropped.WasGone when !isRefusal:
                        return true;
                    // The server answered that it didn't rename the table, so somebody else took the name away.
                    case Dropped.WasGone:
                        throw new ChangesKeptException(TakenAway, ex);
                    default:
                        throw new ChangesKeptException(isRefusal ? $"{ex.Message} {NotRemoved}"
                            : $"The connection to the target server broke, or the server didn't answer, while the new table got its name, so it isn't known whether it did. Look at {_schema}: "
                                + $"if {_name} is there, it is complete; if {TemporaryName} is there, you can drop it.", ex);
                }
            }
        }

        // Whether the server answered the CREATE TABLE: from then on the table is missing only when somebody took it away.
        internal bool IsMade { get; private set; }

        internal string TakenAway => $"Someone renamed or removed the unfinished table {TemporaryName} meanwhile, so {_name} wasn't made. Look at {_schema}.";

        // What the user must know when DropAsync says Unknown.
        internal string NotRemoved => $"The unfinished table {TemporaryName} could not be removed from {_schema}. If it is still there, you can drop it.";

        // And when it says Later.
        internal string RemovedLater => $"The {_work} was stopped, but the server hasn't ended it yet. The unfinished table {TemporaryName} is removed from {_schema} when it has; if it is still there later, you can drop it.";

        // Gone: it isn't there, but whether an earlier DROP did that, whose answer got lost or came together with a Stop, or someone else, nobody knows.
        internal enum Dropped { Yes, WasGone, Gone, Later, Unknown }

        // Removes the table under its own random name: on this connection, or when that is lost, on a new one. Yes also when there was never a table. There is
        // nothing to undo first: a DROP saves the rows that are in the table, and they go with it.
        internal async Task<Dropped> DropAsync()
        {
            if (!_isSent)
            {
                return Dropped.Yes;
            }
            if (_transaction.StillBusy is { } busy)
            {
                // The connection that was given up still holds the table.
                _client.DisposeAfter(DropLaterAsync(_client, busy, DropSql, NoSuchTable));
                return Dropped.Later;
            }
            // Twice, because a Cancel that came too late for its statement can hit the first one. It can also hit it when the table is gone already.
            var mayBeDone = false;
            for (var attempt = 0; attempt < 2 && _client.Connection.State == ConnectionState.Open && _transaction.StillBusy is null; attempt++)
            {
                try
                {
                    await _transaction.DefineAsync(DropSql, TimeoutSeconds, CancellationToken.None);
                    return Dropped.Yes;
                }
                catch (OracleStatementException ex) when (ex.Number == NoSuchTable)
                {
                    return mayBeDone ? Dropped.Gone : Dropped.WasGone;
                }
                catch (Exception)
                {
                    // Once more, and then on a connection of its own.
                    mayBeDone = true;
                }
            }
            return await DropElsewhereAsync(_client, DropSql, NoSuchTable) is var dropped && dropped == Dropped.WasGone && mayBeDone ? Dropped.Gone : dropped;
        }

        private string DropSql => $"DROP TABLE {Temporary} PURGE";

        // When a connection that was given up has ended. sql: a DROP with the schema. missing: the number of the error for something that isn't there.
        internal static async Task DropLaterAsync(OracleClient client, Task busy, string sql, int missing)
        {
            try
            {
                await busy;
            }
            catch (Exception)
            {
                // It is over.
            }
            await DropElsewhereAsync(client, sql, missing);
        }

        internal static async Task<Dropped> DropElsewhereAsync(OracleClient client, string sql, int missing)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds));
                // Not from the pool: its lock timeout would stay.
                var other = await ReconnectAsync(client, limit.Token);
                await using var connection = other.Connection;
                // Behind one address there can be several servers. On another one the table is missing whatever became of it.
                if (!other.Session.IsSameDatabase(client.Session))
                {
                    return Dropped.Unknown;
                }
                await ExecuteAsync(connection, string.Create(CultureInfo.InvariantCulture, $"ALTER SESSION SET DDL_LOCK_TIMEOUT = {LockWaitSeconds}"), limit.Token);
                try
                {
                    await ExecuteAsync(connection, sql, limit.Token);
                    return Dropped.Yes;
                }
                catch (OracleException ex) when (ex.Number == missing)
                {
                    return Dropped.WasGone;
                }
            }
            catch (Exception)
            {
                return Dropped.Unknown;
            }
        }

        // Once more after a second, because what broke the connection is often over by then.
        private static async Task<OracleConnections.Opened> ReconnectAsync(OracleClient client, CancellationToken ct)
        {
            try
            {
                return await client.Connections.OpenAsync(null, pooled: false, ct);
            }
            // Never a second time with a password that was refused: that could lock the account.
            catch (Exception ex) when (ex is not OperationCanceledException && (ex.Data[OracleDatabaseException.NumberKey] as int? ?? OracleConnectErrors.NumberOf(ex)) is not (WrongSignIn or AccountLocked))
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
                return await client.Connections.OpenAsync(null, pooled: false, ct);
            }
        }

        private static async Task ExecuteAsync(OracleConnection connection, string sql, CancellationToken ct)
        {
            await using var command = new OracleCommand(sql, connection) { CommandTimeout = TimeoutSeconds };
            await command.ExecuteNonQueryAsync(ct);
        }
    }
}

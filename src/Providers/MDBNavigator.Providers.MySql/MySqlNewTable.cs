using MDBNavigator.Providers.Abstractions;
using MySqlConnector;
using System.Data;
using System.Text;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // A table that is filled under a name of its own and gets its real one at the end (spec, decision 13), because MySQL can't undo
    // a CREATE TABLE. Nothing here drops a table that it didn't create: the only DROP names the random name, and only after our own
    // CREATE TABLE was sent.
    internal sealed class MySqlNewTable
    {
        // CREATE, RENAME and DROP wait for other sessions that use the table; nobody has a reason to use this one for long.
        private const int LockWaitSeconds = 10;
        private const int TimeoutSeconds = 30;

        private readonly MySqlConnection _connection;
        private readonly MySqlDataSource _dataSource;
        private readonly string _name;
        private readonly string _work;
        private bool _isSent;
        // Which server the table is on (ServerSql).
        private string? _server;

        // The name and port can be the same on two servers (containers of one template); MySQL's server_uuid and MariaDB's server_uid
        // can't. SHOW, because naming a variable that a server doesn't have is an error.
        private const string ServerSql = "SHOW GLOBAL VARIABLES WHERE Variable_name IN ('hostname', 'port', 'server_id', 'server_uuid', 'server_uid')";

        // work: "copy" or "import", for the messages.
        public MySqlNewTable(MySqlConnection connection, MySqlDataSource dataSource, string name, string work)
        {
            _connection = connection;
            _dataSource = dataSource;
            _name = name;
            _work = work;
        }

        public string TemporaryName { get; } = $"_mdbnavigator_{Guid.NewGuid():N}";

        // Before anything is made: is the name free, and may the user do all of it? RENAME TABLE of a table that doesn't exist changes
        // nothing, and the server first looks at the new name and the user's rights: without CREATE, INSERT, ALTER and DROP it
        // would fail only after its last row, and could not even remove its table.
        public async Task CheckAsync(CancellationToken ct)
        {
            _server = await ServerAsync(_connection, ct);
            await CheckNameAsync(_connection, _name, ct);
            try
            {
                await ExecuteAsync(_connection, Rename($"_mdbnavigator_{Guid.NewGuid():N}"), 0, ct);
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.NoSuchTable)
            {
                // What was wanted.
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.TableExists)
            {
                throw new InvalidScriptException(Taken(_connection, _name), ex);
            }
            catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.TableAccessDenied or MySqlErrorCode.DatabaseAccessDenied)
            {
                throw new InvalidScriptException($"{(_work == "copy" ? "A copy" : "An import")} into a new table needs the privileges CREATE, INSERT, ALTER and DROP on the target database. " + new MySqlErrorDescriber().Describe(ex), ex);
            }
        }

        // Without a look at the user's rights: a script is also shown to someone who can't run it.
        public static async Task CheckNameAsync(MySqlConnection connection, string name, CancellationToken ct)
        {
            // Names are utf8mb3: MySQL would write ? for such a character, without a word, and name the table so.
            if (name.Any(char.IsSurrogate))
            {
                throw new InvalidScriptException("The new name has a character that MySQL and MariaDB don't allow in names, such as an emoji.");
            }
            // MariaDB would say that the other table is missing, whether this name is taken or not.
            var bytes = "X'" + Convert.ToHexString(Encoding.UTF8.GetBytes(name)) + "'";
            await using var exists = new MySqlCommand("SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND "
                + $"(CAST(TABLE_NAME AS BINARY) = {bytes} OR @@lower_case_table_names <> 0 AND CAST(LOWER(TABLE_NAME) AS BINARY) = CAST(LOWER(CONVERT({bytes} USING utf8mb4)) AS BINARY))", connection) { CommandTimeout = 0 };
            if (Convert.ToInt64(await exists.ExecuteScalarAsync(ct)) > 0)
            {
                throw new InvalidScriptException(Taken(connection, name));
            }
        }

        private static string Taken(MySqlConnection connection, string name) => $"Something named {name} already exists in {connection.Database}. Choose another name, or add the rows to it if it is a table.";

        // sql: the CREATE TABLE of TemporaryName.
        public async Task CreateAsync(string sql, CancellationToken ct)
        {
            _isSent = true;
            await ExecuteAsync(_connection, sql, 0, ct);
            IsMade = true;
        }

        // Gives the table its name. Returns false when the name was taken meanwhile; then the caller drops the table (DropAsync).
        // Every other end is settled here: true when the table has its name, ChangesKeptException when something stayed or nobody
        // knows, the server's own error when nothing did. Not cancellable: the answer is what the user must learn.
        public async Task<bool> PublishAsync()
        {
            try
            {
                await ExecuteAsync(_connection, Rename(TemporaryName), TimeoutSeconds, CancellationToken.None);
                return true;
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.TableExists)
            {
                return false;
            }
            catch (Exception ex)
            {
                // Whether it has its name now: dropping the temporary one tells, and settles it.
                var dropped = await DropAsync();
                _isSent = false;
                var isRefusal = MySqlTableEditor.IsRefusal(ex);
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
                        throw new ChangesKeptException(isRefusal
                            ? $"{new MySqlErrorDescriber().Describe(ex)} {NotRemoved}"
                            : $"The connection to the target server broke, or the server didn't answer, while the new table got its name, so it isn't known whether it did. Look at {_connection.Database}: "
                                + $"if {_name} is there, it is complete; if {TemporaryName} is there, you can drop it.", ex);
                }
            }
        }

        // Whether the server answered the CREATE TABLE: from then on the table is missing only when somebody took it away.
        public bool IsMade { get; private set; }

        public string TakenAway => $"Someone renamed or removed the unfinished table {TemporaryName} meanwhile, so {_name} wasn't made. Look at {_connection.Database}.";

        // What the user must know when DropAsync says Unknown.
        public string NotRemoved => $"The unfinished table {TemporaryName} could not be removed from {_connection.Database}. If it is still there, you can drop it.";

        internal enum Dropped { Yes, WasGone, Unknown }

        // Removes the table under its own random name: on this connection, or when that is lost or doesn't answer, on a new one.
        // Yes also when there was never a table.
        public async Task<Dropped> DropAsync()
        {
            if (!_isSent)
            {
                return Dropped.Yes;
            }
            if (_connection.State == ConnectionState.Open && await TryDropAsync(_connection) is { } done)
            {
                return done;
            }
            try
            {
                await using var other = await _dataSource.OpenConnectionAsync(new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds)).Token);
                // Behind one address there can be several servers. On another one the table is missing whatever became of it.
                await ExecuteAsync(other, MySqlServerInfo.Parse(other.ServerVersion).AllRowsSql, TimeoutSeconds, CancellationToken.None);
                return await ServerAsync(other, CancellationToken.None) == _server ? await TryDropAsync(other) ?? Dropped.Unknown : Dropped.Unknown;
            }
            catch (Exception)
            {
                return Dropped.Unknown;
            }
        }

        // A DROP that was sent and not answered may have removed the table.
        private bool _isDropUnanswered;

        private async Task<Dropped?> TryDropAsync(MySqlConnection connection)
        {
            var mayBeOurs = _isDropUnanswered;
            try
            {
                // The lost session may still hold the table until the server notices that it is gone.
                await ExecuteAsync(connection, $"SET SESSION lock_wait_timeout = {LockWaitSeconds}", TimeoutSeconds, CancellationToken.None);
                _isDropUnanswered = true;
                await ExecuteAsync(connection, $"DROP TABLE {Quote(TemporaryName)}", TimeoutSeconds, CancellationToken.None);
                return Dropped.Yes;
            }
            catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.BadTable or MySqlErrorCode.NoSuchTable)
            {
                return mayBeOurs ? Dropped.Yes : Dropped.WasGone;
            }
            catch (Exception ex)
            {
                // A refusal is an answer: that DROP removed nothing.
                _isDropUnanswered &= !MySqlTableEditor.IsRefusal(ex);
                return null;
            }
        }

        private static async Task<string?> ServerAsync(MySqlConnection connection, CancellationToken ct)
        {
            await using var command = new MySqlCommand(ServerSql, connection) { CommandTimeout = TimeoutSeconds };
            await using var reader = await command.ExecuteReaderAsync(ct);
            var values = new List<string>();
            while (await reader.ReadAsync(ct))
            {
                values.Add($"{reader.GetString(0)}={reader.GetString(1)}");
            }
            return string.Join(" ", values.Order(StringComparer.Ordinal));
        }

        private string Rename(string from) => $"RENAME TABLE {Quote(from)} TO {Quote(_name)}";

        private static async Task ExecuteAsync(MySqlConnection connection, string sql, int timeout, CancellationToken ct)
        {
            await using var command = new MySqlCommand(sql, connection) { CommandTimeout = timeout };
            await command.ExecuteNonQueryAsync(ct);
        }
    }
}

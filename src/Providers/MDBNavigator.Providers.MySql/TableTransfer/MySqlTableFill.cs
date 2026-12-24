using MDBNavigator.Providers.Abstractions;
using MySqlConnector;
using System.Data;
using System.Globalization;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // What a session was given by its server, before anything is set in it.
    internal sealed class MySqlFillSession
    {
        public string SqlMode { get; init; } = "";
        public long MaxAllowedPacket { get; init; }
        public bool ExplicitTimestamps { get; init; }
        public int LowerCaseNames { get; init; }
        public string TimeZone { get; init; } = "";
    }

    // The target's side of a table copy (MySqlTableCopier) and of a CSV import (MySqlTableImporter): the session, the new table or the
    // transaction, the writer, and the end, with what is left when it goes wrong.
    // - A new table is filled under a temporary name and renamed at the end (MySqlNewTable). An existing one gets all rows in one
    //   transaction. Nothing here drops, empties or changes a table that exists.
    // The order: OpenNewAsync, MakeAsync, OpenWriterAsync, SaveAsync; or OpenExistingAsync, ToUtcAsync when timestamps are written,
    // OpenWriterAsync, SaveAsync. After any error UndoAsync.
    internal sealed class MySqlTableFill
    {
        // A ROLLBACK takes as long as the inserts did, and nothing can stop it or change what it leaves.
        internal static readonly TimeSpan RollbackPatience = TimeSpan.FromSeconds(3);

        // The COMMIT of a big transaction writes all of it to the binary log. A field, so that a test can shorten it.
        internal static int CommitSeconds = 300;

        // Seconds for a table that another session is changing.
        internal const int LockWait = 50;

        // The server ends a session that isn't read, or sends nothing, for a time (net_write_timeout is a minute); here one side waits
        // while the other works, and a slow upload sends nothing for long.
        internal const int IdleSeconds = 28800;

        // MariaDB's own limits for a transaction that waits for its next statement, as here for a slow upload or the source of a copy.
        // All three: one that has written nothing yet counts as a read-only one.
        internal const string NoIdleLimits = "idle_transaction_timeout = 0, idle_readonly_transaction_timeout = 0, idle_write_transaction_timeout = 0";

        // ER_WARNING_NOT_COMPLETE_ROLLBACK, as in MySqlTableEditor.
        private const int NotCompleteRollback = 1196;

        // MariaDB's ER_CHECKREAD, "Record has changed since last read": with innodb_snapshot_isolation (on by default since 11.6) the
        // server undoes the transaction with it.
        private const int RecordChanged = 1020;

        // What is being done, for Stop (_state).
        private const int Filling = 0;
        private const int Saving = 1;
        private const int GivenUp = 2;

        private readonly MySqlClient _client;
        private readonly MySqlConnection _connection;
        private readonly string _table;
        // "copy" or "import", for the messages.
        private readonly string _work;
        private readonly CancellationToken _ct;
        private int _state = Filling;
        // Set before its CREATE TABLE is sent.
        private volatile MySqlNewTable? _newTable;
        private bool _inTransaction;
        // The server answered the COMMIT with an error.
        private bool _isCommitRefused;
        // What is said when nobody saw the rows being undone, for an existing table that has triggers or can have them.
        private volatile string? _triggerWarning;
        private volatile MySqlRowWriter? _writer;

        public MySqlTableFill(MySqlClient client, string table, string work, CancellationToken ct)
        {
            _client = client;
            _connection = client.Connection;
            _table = table;
            _work = work;
            _ct = ct;
        }

        // For a test of a copy from another database type, which sets it for its own copy only.
        internal int LockWaitSeconds { get; init; } = LockWait;

        // Whether the table can have triggers: rows of theirs can cause an error too.
        public bool MayHaveTriggers => _triggerWarning is not null;

        public bool HasWriter => _writer is not null;

        // For work that is left to end by itself, unless it is being saved: that has its own time limit, and only its end says what
        // became of it.
        public bool TryLeave() => Interlocked.CompareExchange(ref _state, GivenUp, Filling) == Filling;

        // Then: what the user must know, or null.
        public string? LeftBehind => _newTable is { } table
            ? $"The {_work} was stopped, but the server hasn't ended it yet. If the unfinished table {table.TemporaryName} is still in {_connection.Database} later, you can drop it."
            : MayHaveStayed;

        // Rows that were sent may have run triggers, and what those wrote to a table without transactions stays.
        private string? MayHaveStayed => _writer is { HasSent: true } ? _triggerWarning : null;

        // ---- A new table ----

        // Sets the session, and checks that the name is free and the user may do all of it. sqlMode: from the session's own.
        public async Task<(MySqlFillSession Session, MySqlNewTable Table)> OpenNewAsync(Func<string, string> sqlMode)
        {
            var session = await OpenSessionAsync(sqlMode, "time_zone = '+00:00', autocommit = 1");
            var table = new MySqlNewTable(_connection, _client.Connections, _table, _work);
            await table.CheckAsync(_ct);
            return (session, table);
        }

        // From here on UndoAsync drops it.
        public Task MakeAsync(MySqlNewTable table, string createTable)
        {
            _newTable = table;
            return table.CreateAsync(createTable, _ct);
        }

        // ---- An existing table ----

        // Begins the transaction and reads the table, which keeps its definition as it is until the end.
        public async Task<(MySqlFillSession Session, MySqlCopyTable Table)> OpenExistingAsync(Func<string, string> sqlMode)
        {
            var session = await OpenSessionAsync(sqlMode, "foreign_key_checks = 1, unique_checks = 1" + (_client.Server.IsMariaDb ? ", check_constraint_checks = 1" : ""));
            await ExecuteAsync("START TRANSACTION");
            _inTransaction = true;
            var table = await MySqlCopyCatalog.ReadTableAsync(_connection, _client.Server, _table, isSource: false, _ct)
                ?? throw new DatabaseObjectNotFoundException($"Table {_table} was not found in {_connection.Database}.");
            if (table.Triggers.Count > 0 || table.HidesTriggers)
            {
                _triggerWarning = $"No rows were added to {_table}, but {(table.Triggers.Count > 0 ? "" : "if it has triggers, ")}"
                    + $"{(table.Triggers.Count > 0 ? "its triggers" : "they")} may have written to a table that can't undo changes.";
            }
            return (session, table);
        }

        // For rows with timestamps (MySqlTableCopySql.Filled says why). Keeps the local time for what the target fills in itself.
        public async Task ToUtcAsync()
        {
            await ExecuteAsync(MySqlTableCopySql.KeepNowSql);
            await ExecuteAsync("SET SESSION time_zone = '+00:00'");
        }

        // ---- The session ----

        // lock_wait_timeout: for another session's ALTER TABLE the server would wait a day or a year. lc_messages: the words of a
        // warning say which column and row it is about (MySqlRowWriter).
        private async Task<MySqlFillSession> OpenSessionAsync(Func<string, string> sqlMode, string settings)
        {
            await ExecuteAsync(_client.Server.AllRowsSql);
            var session = await MySqlCopyCatalog.SessionAsync(_connection, _ct);
            await ExecuteAsync(string.Create(CultureInfo.InvariantCulture,
                $"SET SESSION sql_mode = '{sqlMode(session.SqlMode).Replace("'", "''")}', lock_wait_timeout = {LockWaitSeconds}, wait_timeout = {IdleSeconds}, lc_messages = 'en_US', {(_client.Server.IsMariaDb ? $"{NoIdleLimits}, " : "")}{settings}"));
            return session;
        }

        // ---- The rows ----

        // columns: not quoted. computed: what the server computes in an existing table as it takes a row.
        public async Task<MySqlRowWriter> OpenWriterAsync(IEnumerable<string> columns, long maxPacket, IReadOnlyList<string>? computed, bool areShortNamesSure)
        {
            var name = _newTable?.TemporaryName ?? _table;
            var names = computed is { Count: > 0 } ? new MySqlComputedColumns(computed, areShortNamesSure, _connection.Database, name) : null;
            var listed = await MySqlRowWriter.PrepareAsync(_connection, names is not null, _ct);
            return _writer = new MySqlRowWriter(_connection, Quote(name), columns.Select(Quote), maxPacket, listed, _client.Server.IsMariaDb, names);
        }

        // ---- The end ----

        // Everything is written: the new table gets its name, or the transaction is saved. Until here Stop works.
        public async Task SaveAsync(long rows)
        {
            _ct.ThrowIfCancellationRequested();
            if (Interlocked.CompareExchange(ref _state, Saving, Filling) != Filling)
            {
                throw new OperationCanceledException(_ct);
            }
            if (_newTable is { } table)
            {
                if (!await table.PublishAsync())
                {
                    throw new InvalidScriptException($"Something named {_table} was made in {_connection.Database} during the {_work}. Choose another name.");
                }
                _newTable = null;
                return;
            }
            try
            {
                await ExecuteAsync("COMMIT", CommitSeconds, CancellationToken.None);
            }
            catch (Exception ex) when (!MySqlTableEditor.IsRefusal(ex))
            {
                _inTransaction = false;
                throw new ChangesKeptException($"The target server didn't confirm that it saved the {_work}, so it isn't known whether it did. Look at {_table} in {_connection.Database}: "
                    + string.Create(CultureInfo.InvariantCulture, $"either all {rows} rows were added, or none."), ex);
            }
            catch (Exception)
            {
                // Refused (read_only, say): nothing was saved, but the server may have undone the transaction by itself, before the
                // ROLLBACK that would tell what stays.
                _isCommitRefused = true;
                throw;
            }
            _inTransaction = false;
        }

        // After any error, before anything else is sent. Returns what the user must be told when something stayed, or null.
        public async Task<string?> UndoAsync(Exception failure)
        {
            if (failure is ChangesKeptException)
            {
                return null;
            }
            if (_newTable is { } table)
            {
                return await table.DropAsync() switch
                {
                    MySqlNewTable.Dropped.Unknown => table.NotRemoved,
                    // It was there, so someone else took it away, with the rows in it.
                    MySqlNewTable.Dropped.WasGone when table.IsMade => table.TakenAway,
                    _ => null
                };
            }
            if (!_inTransaction)
            {
                return null;
            }
            if (_connection.State != ConnectionState.Open)
            {
                // A lost session is rolled back by the server, but nobody sees whether all of it.
                return MayHaveStayed;
            }
            var notAllUndone = false;
            void Listen(object sender, MySqlInfoMessageEventArgs e) => notAllUndone |= e.Errors.Any(error => (int)error.ErrorCode == NotCompleteRollback);
            _connection.InfoMessage += Listen;
            var rollback = RollbackAsync();
            if (await Task.WhenAny(rollback, Task.Delay(RollbackPatience)) != rollback)
            {
                _client.DisposeAfter(rollback);
                return MayHaveStayed;
            }
            _connection.InfoMessage -= Listen;
            if (notAllUndone)
            {
                return $"No rows were added to {_table}, but a trigger also wrote to a table that can't roll back, and what it wrote there stays.";
            }
            return await rollback && !_isCommitRefused && !EndedTheTransaction(failure) ? null : MayHaveStayed;
        }

        // After these the server may have undone the whole transaction itself. Its warning 1196 then comes with the error, where
        // the driver doesn't show it, and the ROLLBACK has none.
        private static bool EndedTheTransaction(Exception failure)
            => (failure as MySqlException ?? failure.InnerException as MySqlException) is { } server
                && (server.ErrorCode is MySqlErrorCode.LockDeadlock or MySqlErrorCode.LockWaitTimeout or MySqlErrorCode.LockTableFull || server.Number == RecordChanged);

        // False when the server didn't answer.
        private async Task<bool> RollbackAsync()
        {
            try
            {
                await ExecuteAsync("ROLLBACK", 0, CancellationToken.None);
                return true;
            }
            catch (Exception)
            {
                // The connection is lost, and with it the transaction.
                await MySqlConnection.ClearPoolAsync(_connection);
                return false;
            }
        }

        public Task ExecuteAsync(string sql) => ExecuteAsync(sql, 0, _ct);

        private async Task ExecuteAsync(string sql, int timeout, CancellationToken ct)
        {
            await using var command = new MySqlCommand(sql, _connection) { CommandTimeout = timeout };
            await command.ExecuteNonQueryAsync(ct);
        }
    }
}

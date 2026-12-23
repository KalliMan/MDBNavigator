using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MySqlConnector;
using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;

namespace MDBNavigator.Providers.MySql
{
    // Writes a table of another database type into this client's database. What it becomes here is worked out first
    // (MySqlTransferSql). The table, the transaction and the end are MySqlTableFill's and the INSERT statements MySqlRowWriter's, as in
    // a copy within the type and an import: a new table is filled under a temporary name and gets its own at the end, because
    // these servers can't undo a CREATE TABLE; an existing one gets all rows in one transaction.
    internal sealed class MySqlTransferWriter : ITableTransferWriter
    {
        // How long a review waits for the server, which first ends its own wait for a lock.
        private const int ReviewLockSeconds = 20;

        private const int LockWaitTimeout = 1205;

        private readonly MySqlClient _client;

        public MySqlTransferWriter(MySqlClient client)
        {
            _client = client;
        }

        // Two that a test can shorten, for its own client only: the tests of the two products run at the same time.
        internal TimeSpan ReviewPatience { get; set; } = TimeSpan.FromSeconds(30);
        // How long a copy waits for a table that another session is changing.
        internal int LockWaitSeconds { get; set; } = MySqlTableFill.LockWait;

        // Without ct for the driver: a cancel would open a second connection on the caller's thread, and with a server that has gone
        // silent a statement doesn't end even then. The review only reads the catalog, so nobody has to wait for its end.
        public async Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var work = ReviewAsync(table, spec);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (await Task.WhenAny(work, Task.Delay(ReviewPatience, timer.Token)) != work)
            {
                _client.DisposeAfter(work);
                ct.ThrowIfCancellationRequested();
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture, $"The target server didn't answer in {ReviewPatience.TotalSeconds:0} seconds."));
            }
            timer.Cancel();
            return await work;
        }

        private async Task<TransferReview> ReviewAsync(SharedTable table, TableCopySpec spec)
        {
            var connection = _client.Connection;
            await ExecuteAsync(connection, _client.Server.AllRowsSql);
            var session = await MySqlCopyCatalog.SessionAsync(connection, CancellationToken.None);
            if (spec.Mode == TableCopyMode.Create)
            {
                return MySqlTransferSql.Create(table, spec.TargetSchema, spec.TargetTable, await PlaceAsync(_client, spec, session.MaxAllowedPacket, CancellationToken.None), _client.Server).Review;
            }
            CheckSchema(connection, spec);
            await ExecuteAsync(connection, string.Create(CultureInfo.InvariantCulture, $"SET SESSION lock_wait_timeout = {ReviewLockSeconds}"));
            try
            {
                var target = await MySqlCopyCatalog.ReadTableAsync(connection, _client.Server, spec.TargetTable, isSource: false, CancellationToken.None) ?? throw NotFound(connection, spec);
                return MySqlTransferSql.Append(table, target, session.MaxAllowedPacket).Review;
            }
            catch (MySqlException ex) when (ex.Number == LockWaitTimeout)
            {
                throw BeingChanged(connection, spec, ex);
            }
        }

        public async Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            await using var copy = new Copy(_client, LockWaitSeconds, source, spec, onStarted, onProgress, ct);
            return await copy.RunAsync();
        }

        private static async Task<MySqlTransferPlace> PlaceAsync(MySqlClient client, TableCopySpec spec, long maxPacket, CancellationToken ct)
        {
            string? problem = null;
            // A name that no table can have isn't asked for: the plan says what is wrong with it.
            if (MySqlTransferSql.CanBeName(spec.TargetTable, client.Server))
            {
                try
                {
                    await MySqlNewTable.CheckNameAsync(client.Connection, spec.TargetTable, ct);
                }
                catch (InvalidScriptException ex)
                {
                    problem = ex.Message;
                }
            }
            return new MySqlTransferPlace(client.Connection.Database, await MySqlTableImporter.IsUtf8Async(client.Connection, ct), problem, maxPacket);
        }

        // For an existing table: there is no such schema, so no such table.
        private static void CheckSchema(MySqlConnection connection, TableCopySpec spec)
        {
            if (!string.Equals(spec.TargetSchema, connection.Database, StringComparison.OrdinalIgnoreCase))
            {
                throw new DatabaseObjectNotFoundException($"Table {spec.TargetSchema}.{spec.TargetTable} was not found in {connection.Database}.");
            }
        }

        // As MySqlTableFill says it.
        private static DatabaseObjectNotFoundException NotFound(MySqlConnection connection, TableCopySpec spec) => new($"Table {spec.TargetTable} was not found in {connection.Database}.");

        // As the reading half says it (MySqlSourceDefinition).
        private static InvalidScriptException BeingChanged(MySqlConnection connection, TableCopySpec spec, Exception ex)
            => new($"Table {connection.Database}.{spec.TargetTable} is being changed right now. Try again when that is done.", ex);

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }

        // One copy and its state.
        private sealed class Copy : IAsyncDisposable
        {
            // How often onProgress is called; the caller thins it out (TableCopyLimits.ProgressIntervalMs).
            private const int ProgressIntervalMs = 250;

            // After a Stop, or an error: how long the user waits for the server to end what it does, and to undo it.
            private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

            private const string Stopped = "The copy was stopped.";

            private readonly MySqlClient _client;
            private readonly MySqlConnection _connection;
            private readonly ITableTransferSource _source;
            private readonly TableCopySpec _spec;
            private readonly Func<TableCopyStarted, Task> _onStarted;
            private readonly Func<long, Task> _onProgress;
            private readonly CancellationToken _userCt;
            private readonly MySqlTableFill _fill;
            // The user's Stop for the driver and the source, passed on by another thread: for the statement that runs, the driver opens a
            // second connection (KILL QUERY) before Cancel() returns. It needs no disposing, because nothing asks for its wait handle.
            private readonly CancellationTokenSource _stop = new();
            private readonly TaskCompletionSource _patienceIsOver = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly CancellationTokenRegistration _registration;
            // The new table's, which the server names in its messages.
            private string? _temporaryName;
            private IReadOnlyList<MySqlTransferColumn> _columns = [];
            private IReadOnlyList<SharedColumn> _sources = [];
            // The rows that the server hasn't taken yet, and the number of the first one: for the row that it refuses.
            private readonly Queue<string?[]> _waiting = new();
            private long _firstWaiting = 1;
            private long _rows;
            // What the source's rows or the caller's own code threw; it goes to the caller as it is.
            private Exception? _foreignError;
            // Work of the server that a Stop didn't end in time.
            private Task? _unfinished;

            public Copy(MySqlClient client, int lockWaitSeconds, ITableTransferSource source, TableCopySpec spec, Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct)
            {
                _client = client;
                _connection = client.Connection;
                _source = source;
                _spec = spec;
                _onStarted = onStarted;
                _onProgress = onProgress;
                _userCt = ct;
                _fill = new MySqlTableFill(client, spec.TargetTable, "copy", _stop.Token) { LockWaitSeconds = lockWaitSeconds };
                _registration = ct.Register(() =>
                {
                    // Not a thread of the pool: the driver holds it until its second connection is there.
                    _ = Task.Factory.StartNew(_stop.Cancel, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    _ = Task.Delay(Patience, CancellationToken.None).ContinueWith(_ => _patienceIsOver.TrySetResult(), TaskScheduler.Default);
                });
            }

            public ValueTask DisposeAsync() => _registration.DisposeAsync();

            public async Task<TableCopyResult> RunAsync()
            {
                try
                {
                    return await WriteAsync();
                }
                catch (Exception ex)
                {
                    // Asked before anything else is sent.
                    var isBroken = _connection.State != ConnectionState.Open;
                    var kept = await UndoAsync(ex);
                    if (ex is ChangesKeptException)
                    {
                        throw;
                    }
                    // Whatever a stopped statement throws. Not when something may have stayed: the user must know that.
                    if (_userCt.IsCancellationRequested)
                    {
                        throw kept is null ? new OperationCanceledException(Stopped, ex, _userCt) : new ChangesKeptException(kept, ex);
                    }
                    var failure = ex == _foreignError ? ex : Explained(ex, isBroken);
                    if (kept is not null)
                    {
                        // The value isn't in it, because a message without an inner exception may be logged; this one has one.
                        throw new ChangesKeptException($"{Sentence(new MySqlErrorDescriber().Describe(failure))} {kept}", ex);
                    }
                    ExceptionDispatchInfo.Throw(failure);
                    throw;
                }
            }

            private async Task<TableCopyResult> WriteAsync()
            {
                var (plan, maxPacket) = await (_spec.Mode == TableCopyMode.Create ? MakeAsync() : OpenAsync());
                _columns = plan.Columns;
                _sources = _columns.Select(column => column.Source).ToList();
                await TellAsync(() => _onStarted(new TableCopyStarted { EstimatedRows = _source.Table.EstimatedRows, SkippedColumns = plan.Review.SkippedColumns }));

                var fills = plan.Filled?.Fills ?? [];
                var writer = await WaitAsync(_fill.OpenWriterAsync(_columns.Select(column => column.Target.Name).Concat(fills.Select(fill => fill.Target)), maxPacket,
                    plan.Filled?.Computed, plan.Filled?.AreShortNamesSure ?? false));
                await SendRowsAsync(writer, fills);

                // The last moment to stop.
                _userCt.ThrowIfCancellationRequested();
                await _fill.SaveAsync(_rows);
                return new TableCopyResult { RowsCopied = _rows, SkippedColumns = plan.Review.SkippedColumns, Notes = plan.Review.Notes(_source.RowRemarks) };
            }

            private async Task<(MySqlTransferPlan Plan, long MaxPacket)> MakeAsync()
            {
                var maxPacket = (await WaitAsync(MySqlCopyCatalog.SessionAsync(_connection, _stop.Token))).MaxAllowedPacket;
                var plan = Checked(MySqlTransferSql.Create(_source.Table, _spec.TargetSchema, _spec.TargetTable, await WaitAsync(PlaceAsync(_client, _spec, maxPacket, _stop.Token)), _client.Server));
                var (_, table) = await WaitAsync(_fill.OpenNewAsync(MySqlTableImportSql.NewTableSqlMode));
                _temporaryName = table.TemporaryName;
                await WaitAsync(_fill.MakeAsync(table, plan.CreateTable!(table.TemporaryName)));
                return (plan, maxPacket);
            }

            private async Task<(MySqlTransferPlan Plan, long MaxPacket)> OpenAsync()
            {
                CheckSchema(_connection, _spec);
                MySqlFillSession session;
                MySqlCopyTable target;
                try
                {
                    // From here to the end of the transaction nobody can drop the table or change a column.
                    (session, target) = await WaitAsync(_fill.OpenExistingAsync(MySqlTableEdits.ApplySqlMode));
                }
                catch (MySqlException ex) when (ex.Number == LockWaitTimeout)
                {
                    throw BeingChanged(_connection, _spec, ex);
                }
                var plan = Checked(MySqlTransferSql.Append(_source.Table, target, session.MaxAllowedPacket));
                if (plan.Filled!.InUtc)
                {
                    await WaitAsync(_fill.ToUtcAsync());
                }
                return (plan, session.MaxAllowedPacket);
            }

            private static MySqlTransferPlan Checked(MySqlTransferPlan plan) => plan.Review.Blocker is { } blocker ? throw new InvalidScriptException(blocker) : plan;

            // ---- The rows ----

            private async Task SendRowsAsync(MySqlRowWriter writer, IReadOnlyList<(string Target, string Value)> fills)
            {
                var texts = new string?[_columns.Count];
                var nextProgress = Environment.TickCount64 + ProgressIntervalMs;
                await foreach (var row in ReadRowsAsync(_stop.Token))
                {
                    _rows++;
                    _waiting.Enqueue(row);
                    for (var i = 0; i < texts.Length; i++)
                    {
                        (texts[i], var problem) = _columns[i].Read(row[i]);
                        if (problem is not null)
                        {
                            throw Refused(row, _rows, i, problem);
                        }
                    }
                    await AskAsync(row, texts);

                    writer.BeginRow();
                    for (var i = 0; i < texts.Length; i++)
                    {
                        _columns[i].Write(writer, texts[i]);
                    }
                    foreach (var (_, value) in fills)
                    {
                        writer.Value(value);
                    }
                    var end = writer.EndRowAsync(_stop.Token);
                    if (!end.IsCompletedSuccessfully)
                    {
                        await WaitAsync(end);
                    }
                    while (_firstWaiting <= writer.Written)
                    {
                        _waiting.Dequeue();
                        _firstWaiting++;
                    }
                    // Here and not from a timer, so that an error of the caller's ends the copy like one of the rows, and never comes
                    // when they are saved.
                    if (Environment.TickCount64 >= nextProgress)
                    {
                        await TellAsync(() => _onProgress(_rows));
                        nextProgress = Environment.TickCount64 + ProgressIntervalMs;
                    }
                }
                await WaitAsync(writer.FlushAsync(_stop.Token));
                await TellAsync(() => _onProgress(_rows));
            }

            // Some character sets have two codes for a character or mix two up, without an error, and the servers' message doesn't always
            // name the row. So they are asked about each character once, before its row is sent, all of a row's in one statement.
            private async Task AskAsync(string?[] row, string?[] texts)
            {
                List<(int Column, string Sql, string Text)>? asked = null;
                for (var i = 0; i < texts.Length; i++)
                {
                    if (_columns[i].Question(texts[i]) is var (sql, text))
                    {
                        (asked ??= []).Add((i, sql, text));
                    }
                }
                if (asked is null)
                {
                    return;
                }
                var answers = await WaitAsync(AnswersAsync(asked));
                for (var i = 0; i < asked.Count; i++)
                {
                    if (_columns[asked[i].Column].Answered(asked[i].Text, answers[i]) is { } problem)
                    {
                        throw Refused(row, _rows, asked[i].Column, problem);
                    }
                }
            }

            private async Task<string?[]> AnswersAsync(List<(int Column, string Sql, string Text)> asked)
            {
                await using var command = new MySqlCommand { Connection = _connection, CommandTimeout = 0 };
                var parts = new List<string>();
                foreach (var (_, sql, text) in asked)
                {
                    var name = string.Create(CultureInfo.InvariantCulture, $"@mdbnav_{parts.Count}");
                    parts.Add(sql.Replace(MySqlImportColumn.AskedText, name));
                    command.Parameters.Add(new MySqlParameter(name, Encoding.UTF8.GetBytes(text)));
                }
                command.CommandText = "SELECT " + string.Join(", ", parts);
                await using var reader = await command.ExecuteReaderAsync(_stop.Token);
                await reader.ReadAsync(_stop.Token);
                return Enumerable.Range(0, asked.Count).Select(i => reader.IsDBNull(i) ? null : reader.GetString(i)).ToArray();
            }

            // Tells the caller something. Notes what its code throws: a lost connection of its own must not look like the server's.
            private async Task TellAsync(Func<Task> call)
            {
                try
                {
                    await call();
                }
                catch (Exception ex)
                {
                    _foreignError = ex;
                    throw;
                }
            }

            // The source's rows. Notes what it throws.
            private async IAsyncEnumerable<string?[]> ReadRowsAsync([EnumeratorCancellation] CancellationToken ct)
            {
                await using var reader = _source.ReadRows(_sources, ct).GetAsyncEnumerator(ct);
                while (await NextAsync(reader))
                {
                    yield return reader.Current;
                }
            }

            private async ValueTask<bool> NextAsync(IAsyncEnumerator<string?[]> reader)
            {
                _userCt.ThrowIfCancellationRequested();
                try
                {
                    return await reader.MoveNextAsync();
                }
                catch (Exception ex)
                {
                    _foreignError = ex;
                    throw;
                }
            }

            // ---- The end ----

            // A call to the server. When it doesn't end some seconds after a Stop, it is left to end by itself, so that the source is
            // closed and the user gets an answer. Not while the copy is being saved: that isn't waited for here.
            private async Task<T> WaitAsync<T>(Task<T> call)
            {
                await WaitAsync((Task)call);
                return await call;
            }

            private async Task WaitAsync(Task call)
            {
                if (!call.IsCompleted && await Task.WhenAny(call, _patienceIsOver.Task) != call && _fill.TryLeave())
                {
                    _unfinished = call;
                    throw new OperationCanceledException(Stopped, _userCt);
                }
                await call;
            }

            // After any error. Returns what the user must be told when something stayed or may have, or null.
            private async Task<string?> UndoAsync(Exception failure)
            {
                var undo = _unfinished is null ? _fill.UndoAsync(failure) : UndoLaterAsync(_unfinished, failure);
                // To drop a new table can take longer than anybody wants to wait: on a second connection, when this one is lost. After a
                // Stop the time counts from there.
                if (_unfinished is null && await Task.WhenAny(undo, _userCt.IsCancellationRequested ? _patienceIsOver.Task : Task.Delay(Patience)) == undo)
                {
                    return await undo;
                }
                _client.DisposeAfter(undo);
                return _fill.LeftBehind;
            }

            private async Task<string?> UndoLaterAsync(Task unfinished, Exception failure)
            {
                await unfinished.ContinueWith(_ => { }, TaskScheduler.Default);
                return await _fill.UndoAsync(failure);
            }

            // ---- Errors ----

            private TransferValueException Refused(string?[] row, long number, int column, string problem, Exception? inner = null) => new(_source.Table, _sources, row, number, column, problem, inner);

            private Exception Explained(Exception ex, bool isBroken)
            {
                switch (ex)
                {
                    case MySqlRowRefusedException refused:
                        return Explained(refused);
                    case InvalidScriptException or DatabaseObjectNotFoundException or OperationCanceledException:
                        return ex;
                    // Any exception: on a connection that is closed already the driver says so with an InvalidOperationException.
                    case Exception when isBroken || MySqlConnectionLostException.IsLost(ex):
                        return new InvalidScriptException("The connection to the target server broke during the copy.", ex);
                    case MySqlException:
                        return new InvalidScriptException(Named(new MySqlErrorDescriber().Describe(ex)), ex);
                    default:
                        return ex;
                }
            }

            // The server names the row in the statement, and often the column. Without a column, or when a trigger can be meant, only its
            // words are left: a duplicate key and a foreign key name the constraint, but no row.
            private InvalidScriptException Explained(MySqlRowRefusedException refused)
            {
                var text = Named(refused.Text);
                if (_fill.MayHaveTriggers && refused is { Row: not null, InnerException: not null })
                {
                    return new InvalidScriptException($"{Sentence(text)} The target has triggers, or may have some that this user can't see, so the row isn't known: this can be about a row that one of them wrote.", refused);
                }
                if (refused.Row is not { } number || number < _firstWaiting || number - _firstWaiting >= _waiting.Count)
                {
                    return new InvalidScriptException(text, refused);
                }
                var row = _waiting.ElementAt((int)(number - _firstWaiting));
                // A row that is too long for a statement: the longest value has most to do with it.
                var column = refused.InnerException is null ? Enumerable.Range(0, row.Length).MaxBy(i => row[i]?.Length ?? 0)
                    : _columns.ToList().FindIndex(column => column.Target.Name.Equals(refused.Column, StringComparison.OrdinalIgnoreCase));
                return column >= 0 ? Refused(row, number, column, text, refused)
                    : new InvalidScriptException(string.Create(CultureInfo.InvariantCulture, $"Row {number}: {Sentence(text)}"), refused);
            }

            // The server knows a new table by its temporary name only.
            private string Named(string text) => _temporaryName is null ? text : text.Replace(_temporaryName, _spec.TargetTable);

            private static string Sentence(string text) => text.EndsWith('.') ? text : text + ".";
        }
    }
}

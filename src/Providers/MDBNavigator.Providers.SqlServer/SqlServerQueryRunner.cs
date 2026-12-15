using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Data.Common;
using System.Data.SqlTypes;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;

namespace MDBNavigator.Providers.SqlServer
{
    // Runs a script batch by batch (SqlServerScriptSplitter), one command per batch, and streams every result set a batch
    // returns, each with its own number in the run (spec decision 15). Mirrors PostgresQueryRunner; what differs:
    // - Errors up to class 16 arrive as InfoMessage events (FireInfoMessageEventOnUserErrors), not as exceptions from the
    //   reader, so a batch that SQL Server goes on with after an error still streams its later result sets in order.
    //   They are thrown together once the batch has ended (SqlServerBatchException): the run stops after the failing
    //   batch (decision 16). SqlClient still throws an error of class 17 to 19 (RAISERROR 17, 701 out of memory, 1105
    //   a full filegroup) and a timeout; InBatchAsync turns them into the batch's last error, after those before them,
    //   and the batch is not read further. Stop and errors of class 20 and up (the connection is gone) stay as they are.
    // - Messages of class 10 or less (PRINT, RAISERROR up to 10, warnings) go to onNotice as INFO, tagged with the batch
    //   that is running; SQL Server's "The statement has been terminated." goes under the error it follows instead
    //   (OnServerMessage).
    // - At the row limit a cancel ends the whole batch on the server, so SqlServerStatementRules allows it only for a batch
    //   that is one SELECT and nothing else.
    // - A transaction the script leaves open is rolled back here, and the isolation level set back: the pool would keep the
    //   transaction, locks included, until the connection is used again, and the isolation level even then.
    // - A batch is run and read with SqlClient's synchronous calls, on a thread of its own (InBatchAsync), because only
    //   those can be stopped in every batch. While an asynchronous call waits, SqlCommand.Cancel doesn't return as long as
    //   SQL Server keeps sending something, even if only "statement done": "WHILE 1=1 SET @x = @x" or a loop of PRINTs then
    //   ran on after Stop and past the time limit (checked with SqlClient 8.0.0).
    // StreamPlan asks for plans with SQL Server's own switches, SHOWPLAN_XML and STATISTICS XML (SqlServerShowplan).
    internal sealed class SqlServerQueryRunner : IQueryRunner
    {
        // Values of this size or less are always read whole: numbers, dates, short text. Only big values are cut.
        private const int SmallValueBytes = 1024;

        // A batch is sent when it has batchSize rows or its values reach this many bytes.
        private const int BatchTargetBytes = 1024 * 1024;

        // Characters (or bytes) read at a time from a value that may be cut.
        private const int ChunkSize = 4096;

        // What a value other than text and binary counts toward the row's bytes: about what SQL Server sends for most of
        // them (bigint, float, datetime); none is more than 17 bytes, except a sql_variant holding text.
        private const int FixedValueBytes = 8;

        // EndSession at the end of a run that takes longer gives up, and the connection is taken out of the pool instead
        // (RollBackOpenTransactionAsync).
        private const int RollbackTimeoutSeconds = 5;

        // SSMS's header for a column without a name (select 1).
        internal const string NoColumnName = "(No column name)";

        private readonly SqlConnection _connection;

        public SqlServerQueryRunner(SqlConnection connection)
        {
            _connection = connection;
        }

        public async IAsyncEnumerable<QueryStreamItem> StreamQuery(
            string script,
            int batchSize,
            int? commandTimeoutSeconds = null,
            int? maxRowsPerResultSet = null,
            int? maxRowBytes = null,
            QueryStreamStats? stats = null,
            Action<QueryNotice>? onNotice = null,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var batches = SqlServerScriptSplitter.Split(script);
            var nextResultSetIndex = 0;

            // The running batch's errors: a new collection for each batch, which also keeps the batch, for the error's place.
            // Filled by SqlClient's thread while it reads; only added to there, never thrown from (it runs inside the read).
            var errors = new SqlServerBatchErrors();
            // The batch that is running: SQL Server's messages are tagged with it, as PostgresQueryRunner tags its notices.
            var runningBatch = 0;
            Action<string>? notice = onNotice is null
                ? null
                : text => onNotice(new QueryNotice(runningBatch, NoticeSeverity, text, Detail: null, Hint: null));
            void OnMessage(object sender, SqlInfoMessageEventArgs e)
            {
                foreach (SqlError error in e.Errors)
                {
                    OnServerMessage(SqlServerBatchError.From(error), errors, notice);
                }
            }

            // Only a batch with a word that changes something can leave a transaction open (BEGIN, SET IMPLICIT_TRANSACTIONS,
            // EXEC of a procedure that begins one); the run starts on a connection the pool has reset, with none open.
            var mayHaveOpenedTransaction = false;

            _connection.FireInfoMessageEventOnUserErrors = true;
            _connection.InfoMessage += OnMessage;
            try
            {
                for (var index = 0; index < batches.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();

                    var batch = batches[index];
                    errors = new SqlServerBatchErrors(batch);
                    runningBatch = index;
                    // The transaction is asked about before the batch, and only for a batch the rules would cancel: while
                    // its reader is open the connection can't run anything else (no MARS).
                    var mayCancel = maxRowsPerResultSet.HasValue
                        && SqlServerStatementRules.CanCancelAtRowLimit(batch, inTransaction: false)
                        && !(mayHaveOpenedTransaction && await TransactionOpenAsync(commandTimeoutSeconds, ct));
                    mayHaveOpenedTransaction |= batch.HasNonReadingWord;

                    yield return new StatementStarted { StatementIndex = index, StatementCount = batches.Count, Line = batch.Line, Offset = batch.Offset };

                    await using var command = new SqlCommand(batch.Text, _connection);
                    if (commandTimeoutSeconds.HasValue)
                    {
                        command.CommandTimeout = commandTimeoutSeconds.Value;
                    }
                    await using var stop = new StopOnCancel(command, ct);

                    var batchClock = Stopwatch.StartNew();
                    long batchRows = 0;
                    var resultSetCount = 0;
                    var recordsAffected = -1;
                    var cancelled = false;
                    var readToEnd = false;
                    SqlDataReader? reader = null;
                    try
                    {
                        reader = await InBatchAsync(() => command.ExecuteReader(CommandBehavior.SequentialAccess), errors, ct);
                        do
                        {
                            if (reader.FieldCount == 0)
                            {
                                continue;
                            }

                            var resultSetIndex = nextResultSetIndex++;
                            resultSetCount++;
                            var schema = reader.GetColumnSchema();
                            var columns = new ColumnInfo[reader.FieldCount];
                            var readers = new ColumnReader[reader.FieldCount];
                            for (var i = 0; i < reader.FieldCount; i++)
                            {
                                var typeName = reader.GetDataTypeName(i);
                                var clrType = reader.GetFieldType(i);
                                var name = reader.GetName(i);
                                columns[i] = new ColumnInfo(name.Length == 0 ? NoColumnName : name, CategoryOf(clrType, typeName), DisplayTypeName(typeName));
                                readers[i] = ColumnReaderFor(clrType, typeName, schema[i].ColumnSize);
                            }

                            var batchIndex = 0;
                            var isFirstBatch = true;
                            long resultRows = 0;
                            RowPage page;
                            while (true)
                            {
                                var rowsLeft = maxRowsPerResultSet - resultRows;
                                page = await InBatchAsync(() => ReadPage(reader, readers, batchSize, rowsLeft, maxRowBytes, ct), errors, ct);
                                resultRows += page.Rows.Count;
                                batchRows += page.Rows.Count;
                                if (stats != null) stats.RowCount += page.Rows.Count;
                                if (page.IsLast)
                                {
                                    break;
                                }
                                yield return new QueryBatch
                                {
                                    StatementIndex = index,
                                    ResultSetIndex = resultSetIndex,
                                    IsFirstBatch = isFirstBatch,
                                    IsLastBatch = false,
                                    BatchIndex = batchIndex,
                                    Columns = isFirstBatch ? columns : null,
                                    Rows = page.Rows.ToArray()
                                };
                                isFirstBatch = false;
                                batchIndex++;
                            }

                            var limitReached = page.LimitReached;
                            var canCancel = limitReached && mayCancel;
                            yield return new QueryBatch
                            {
                                StatementIndex = index,
                                ResultSetIndex = resultSetIndex,
                                IsFirstBatch = isFirstBatch,
                                IsLastBatch = true,
                                BatchIndex = batchIndex,
                                Columns = isFirstBatch ? columns : null,
                                Rows = page.Rows.ToArray(),
                                Truncated = limitReached,
                                SkippingRest = limitReached && !canCancel
                            };

                            if (limitReached)
                            {
                                if (stats != null) stats.Truncated = true;
                                if (canCancel)
                                {
                                    await StopReaderAsync(command, reader);
                                    cancelled = true;
                                    break;
                                }
                                await InBatchAsync(() => SkipRows(reader, ct), errors, ct);
                            }
                        }
                        while (await InBatchAsync(reader.NextResult, errors, ct));

                        if (!cancelled)
                        {
                            // A cancel can also look like the batch's normal end; a stopped run must never be called complete.
                            ct.ThrowIfCancellationRequested();
                            recordsAffected = reader.RecordsAffected;
                            if (stats != null && recordsAffected >= 0)
                            {
                                stats.RecordsAffected = Math.Max(stats.RecordsAffected, 0) + recordsAffected;
                            }
                        }
                        await reader.DisposeAsync();
                        readToEnd = true;
                    }
                    finally
                    {
                        if (!readToEnd && reader is { IsClosed: false })
                        {
                            await AbandonReaderAsync(command, reader);
                        }
                    }
                    batchClock.Stop();

                    if (errors.Any)
                    {
                        throw errors.ToException();
                    }

                    yield return new StatementFinished
                    {
                        StatementIndex = index,
                        Line = batch.Line,
                        Offset = batch.Offset,
                        RowCount = batchRows,
                        ResultSetCount = resultSetCount,
                        RecordsAffected = recordsAffected,
                        ElapsedMs = batchClock.ElapsedMilliseconds
                    };
                }
            }
            finally
            {
                _connection.InfoMessage -= OnMessage;
                // Reset before the rollback, not after: with the flag set, an error of class 16 or less in the rollback would
                // come as an event nobody listens to any more, and the rollback would look as if it had worked. Reset, it
                // throws, and RollBackOpenTransactionAsync clears the pool.
                _connection.FireInfoMessageEventOnUserErrors = false;
                await RollBackOpenTransactionAsync();
            }
        }

        // The plans of one batch. Explain: SET SHOWPLAN_XML, which makes SQL Server answer every batch with its plan instead
        // of running it. Explain Analyze: SET STATISTICS XML, which runs the batch and sends a plan after each statement's
        // results, in a transaction that is rolled back. The batch is checked before anything goes to the server.
        public async IAsyncEnumerable<QueryStreamItem> StreamPlan(
            string script,
            bool analyze,
            int? commandTimeoutSeconds = null,
            int? maxRowBytes = null,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var batch = SqlServerShowplan.Check(script, analyze);
            yield return new StatementStarted { StatementIndex = 0, StatementCount = 1, Line = batch.Line, Offset = batch.Offset };

            var plan = await ReadPlanAsync(batch, analyze, commandTimeoutSeconds, maxRowBytes, ct);
            yield return new QueryBatch
            {
                StatementIndex = 0,
                ResultSetIndex = 0,
                IsFirstBatch = true,
                IsLastBatch = true,
                BatchIndex = 0,
                // The type name tells the UI which plan format this is.
                Columns = [new ColumnInfo("QUERY PLAN", DbTypeCategory.Text, "xml")],
                Rows = [[plan]]
            };
        }

        // Begins Explain Analyze. A BEGIN TRANSACTION alone isn't enough, because a trigger can end the transaction. So:
        // - IMPLICIT_TRANSACTIONS: what runs after the transaction ended begins a new one, instead of committing by itself.
        // - The many BEGINs: each COMMIT only takes one off the count, so a trigger's COMMIT commits nothing. More than the
        //   statements a run may have (SqlServerShowplan.MaxPlans), each of which can fire such a trigger.
        // - The marker: a row written inside the transaction, into a table made before it. EndAnalyze reads from it what
        //   became of the transaction. (A table made inside it would lock tempdb's catalog for everyone.)
        // Two more have such a marker, each for its own kind of work: SqlServerGuardedTransaction and SqlServerTableCopier.
        private static readonly string BeginAnalyze =
            "CREATE TABLE #mdbnavigator_analyze (x int); SET IMPLICIT_TRANSACTIONS ON; "
            + string.Concat(Enumerable.Repeat("BEGIN TRANSACTION; ", 128))
            + "INSERT #mdbnavigator_analyze VALUES (1); SET STATISTICS XML ON";

        // Undoes the batch and answers what became of the transaction (AnalyzeEnd). The marker's row is looked for twice:
        // - before the rollback: gone means that something in the batch rolled the transaction back. If one is open again all
        //   the same (Restarted), something ran after that, and may have committed.
        // - after the rollback: still there means that something committed it.
        // NOEXEC, FMTONLY and PARSEONLY first: with one of them on, SQL Server answers everything with success and runs
        // nothing. Then the isolation level: the batch may have set one that can't read the marker. STATISTICS PROFILE
        // too: left on, it puts a result set of its own before the answer.
        private const string EndAnalyze =
            "SET PARSEONLY OFF; SET FMTONLY OFF; SET NOEXEC OFF; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; "
            + "SET STATISTICS XML OFF; SET STATISTICS PROFILE OFF; SET IMPLICIT_TRANSACTIONS OFF; "
            + "DECLARE @intact bit = 0, @open bit = IIF(@@TRANCOUNT > 0, 1, 0), @kept bit = 0; "
            + "IF EXISTS (SELECT 1 FROM #mdbnavigator_analyze) SET @intact = 1; "
            + "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION; "
            + "IF EXISTS (SELECT 1 FROM #mdbnavigator_analyze) SET @kept = 1; "
            + "DROP TABLE #mdbnavigator_analyze; "
            + "SELECT CASE WHEN @kept = 1 THEN 1 WHEN @intact = 1 THEN 0 WHEN @open = 1 THEN 2 ELSE 3 END";

        private enum AnalyzeEnd { Undone = 0, Committed = 1, Restarted = 2, RolledBackInside = 3, Unknown = 4 }

        private async Task<string> ReadPlanAsync(SqlServerBatch batch, bool analyze, int? commandTimeoutSeconds, int? maxRowBytes, CancellationToken ct)
        {
            ExceptionDispatchInfo? failure = null;
            var plans = new SqlServerShowplan.Plans();
            var batchSent = false;
            try
            {
                if (analyze)
                {
                    await using var begin = NewCommand(BeginAnalyze, commandTimeoutSeconds);
                    await begin.ExecuteNonQueryAsync(ct);
                }
                else
                {
                    await TurnOnShowplanAsync(commandTimeoutSeconds, ct);
                }
                batchSent = true;
                await ReadPlansAsync(batch, plans, commandTimeoutSeconds, maxRowBytes, ct);
            }
            catch (Exception ex)
            {
                // Rethrown below: first the session is put back, which also tells whether something stayed.
                failure = ExceptionDispatchInfo.Capture(ex);
            }

            if (!analyze)
            {
                await EndExplainAsync();
            }
            else
            {
                var end = await EndAnalyzeAsync(commandTimeoutSeconds);
                if (batchSent && WarningOf(end, batch, failure?.SourceException) is { } warning)
                {
                    throw new ChangesKeptException(warning, failure?.SourceException);
                }
            }
            failure?.Throw();
            // Stopped while the rollback ran, which nothing can stop: the run still ends as stopped.
            ct.ThrowIfCancellationRequested();
            return plans.ToString();
        }

        // What the user must be told about the rollback, or null when everything was undone.
        private static string? WarningOf(AnalyzeEnd end, SqlServerBatch batch, Exception? failure) => end switch
        {
            AnalyzeEnd.Undone => null,
            AnalyzeEnd.Committed => SqlServerShowplan.CommittedMessage,
            AnalyzeEnd.Restarted => SqlServerShowplan.RolledBackInsideMessage,
            // Error 3609, or no error at all: a trigger did it.
            AnalyzeEnd.RolledBackInside when failure is null || failure is SqlServerBatchException error && error.Errors.Any(e => e.Number == EndedInTrigger)
                => SqlServerShowplan.RolledBackInsideMessage,
            // Another error, or Stop: SQL Server itself rolls back for some (a failed conversion), but a trigger may have done
            // it before and the batch caught its error. Nothing tells the two apart.
            AnalyzeEnd.RolledBackInside => SqlServerShowplan.MayFireTrigger(batch) ? SqlServerShowplan.EndedEarlyMessage : null,
            _ => SqlServerShowplan.NotConfirmedMessage
        };

        // "The transaction ended in the trigger. The batch has been aborted."
        private const int EndedInTrigger = 3609;

        // SHOWPLAN_XML must be a batch of its own. If it were not on, the user's batch would run, and the user asked for an
        // estimate: so it is proved with a harmless batch first. SqlClient throws an error in the SET (the event flag isn't
        // set yet), and never reconnects by itself in between (ConnectRetryCount=0). The user's batch can't turn it off:
        // SQL Server refuses a SET SHOWPLAN_XML next to other statements, and EXEC only compiles.
        private async Task TurnOnShowplanAsync(int? commandTimeoutSeconds, CancellationToken ct)
        {
            await using (var command = NewCommand("SET SHOWPLAN_XML ON", commandTimeoutSeconds))
            {
                await command.ExecuteNonQueryAsync(ct);
            }
            await using var probe = NewCommand("SELECT 1", commandTimeoutSeconds);
            await using var reader = await probe.ExecuteReaderAsync(ct);
            if (reader.FieldCount != 1 || reader.GetName(0) != SqlServerShowplan.ColumnName)
            {
                throw new InvalidOperationException("SQL Server did not switch to showing plans, so the batch was not sent.");
            }
        }

        // Sends the batch and keeps the plans among its result sets; the user's own rows are read and dropped. Errors as in
        // StreamQuery. Messages (PRINT) are dropped: a plan run has no Messages tab.
        private async Task ReadPlansAsync(SqlServerBatch batch, SqlServerShowplan.Plans plans, int? commandTimeoutSeconds, int? maxRowBytes, CancellationToken ct)
        {
            var errors = new SqlServerBatchErrors(batch);
            void OnMessage(object sender, SqlInfoMessageEventArgs e)
            {
                foreach (SqlError error in e.Errors)
                {
                    OnServerMessage(SqlServerBatchError.From(error), errors, notice: null);
                }
            }

            _connection.FireInfoMessageEventOnUserErrors = true;
            _connection.InfoMessage += OnMessage;
            try
            {
                await using var command = NewCommand(batch.Text, commandTimeoutSeconds);
                await using var stop = new StopOnCancel(command, ct);
                SqlDataReader? reader = null;
                var readToEnd = false;
                try
                {
                    reader = await InBatchAsync(() => command.ExecuteReader(CommandBehavior.SequentialAccess), errors, ct);
                    await InBatchAsync(() => ReadPlans(reader, plans, maxRowBytes, ct), errors, ct);
                    await reader.DisposeAsync();
                    readToEnd = true;
                }
                finally
                {
                    if (!readToEnd && reader is { IsClosed: false })
                    {
                        await AbandonReaderAsync(command, reader);
                    }
                }

                if (errors.Any)
                {
                    throw errors.ToException();
                }
            }
            finally
            {
                _connection.InfoMessage -= OnMessage;
                _connection.FireInfoMessageEventOnUserErrors = false;
            }
        }

        // The bytes of all plans together. Every result set is read; only a plan is kept.
        private static long ReadPlans(SqlDataReader reader, SqlServerShowplan.Plans plans, int? maxRowBytes, CancellationToken ct)
        {
            long bytes = 0;
            do
            {
                var isPlan = reader.FieldCount == 1 && reader.GetName(0) == SqlServerShowplan.ColumnName;
                while (reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    if (!isPlan || reader.IsDBNull(0))
                    {
                        continue;
                    }
                    var (plan, chars) = ReadPlanText(reader, (maxRowBytes - bytes) / sizeof(char), ct);
                    bytes += chars * sizeof(char);
                    if (plan is null)
                    {
                        // Refused rather than cut: half a plan can't be read.
                        throw new InvalidScriptException(
                            $"The plan is {CutCellText.Size(bytes)}, more than this server's limit of {CutCellText.Size(maxRowBytes!.Value)} per row (QueryExecution:MaxRowBytes).");
                    }
                    plans.Add(plan);
                }
            }
            while (reader.NextResult());
            return bytes;
        }

        // The whole text, or null when it is longer than maxChars; its length either way, for the message.
        private static (string? Text, long Chars) ReadPlanText(SqlDataReader reader, long? maxChars, CancellationToken ct)
        {
            using var text = reader.GetTextReader(0);
            var kept = new StringBuilder();
            var buffer = new char[ChunkSize];
            long chars = 0;
            int count;
            while ((count = text.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                chars += count;
                if (chars <= (maxChars ?? long.MaxValue))
                {
                    kept.Append(buffer, 0, count);
                }
            }
            return (chars <= (maxChars ?? long.MaxValue) ? kept.ToString() : null, chars);
        }

        // Both put the session back in every outcome, Stop included. When no answer comes, ClearPool marks this connection to
        // be closed instead of pooled when the client disposes it, and the server ends the session.

        private async Task EndExplainAsync()
        {
            if (_connection.State != ConnectionState.Open)
            {
                return;
            }
            try
            {
                await using var off = NewCommand("SET SHOWPLAN_XML OFF", RollbackTimeoutSeconds);
                await off.ExecuteNonQueryAsync(CancellationToken.None);
                await using var probe = NewCommand("SELECT 1", RollbackTimeoutSeconds);
                if (await probe.ExecuteScalarAsync(CancellationToken.None) is int)
                {
                    return;
                }
            }
            catch (Exception)
            {
                // Closed below.
            }
            SqlConnection.ClearPool(_connection);
        }

        // With the run's own timeout, as PostgreSQL's ROLLBACK: undoing can take longer than the changes did, and nobody can
        // say "rolled back" before it is done. Not stopped by the token either; SQL Server can't stop a rollback.
        private async Task<AnalyzeEnd> EndAnalyzeAsync(int? commandTimeoutSeconds)
        {
            if (_connection.State != ConnectionState.Open)
            {
                return AnalyzeEnd.Unknown;
            }
            try
            {
                await using var command = NewCommand(EndAnalyze, commandTimeoutSeconds);
                if (await command.ExecuteScalarAsync(CancellationToken.None) is int end)
                {
                    return (AnalyzeEnd)end;
                }
            }
            catch (Exception)
            {
                // Closed below; the user is told that it isn't confirmed.
            }
            SqlConnection.ClearPool(_connection);
            return AnalyzeEnd.Unknown;
        }

        private SqlCommand NewCommand(string text, int? commandTimeoutSeconds)
        {
            var command = new SqlCommand(text, _connection);
            if (commandTimeoutSeconds.HasValue)
            {
                command.CommandTimeout = commandTimeoutSeconds.Value;
            }
            return command;
        }

        private async Task<bool> TransactionOpenAsync(int? commandTimeoutSeconds, CancellationToken ct)
        {
            await using var command = new SqlCommand("SELECT @@TRANCOUNT", _connection);
            if (commandTimeoutSeconds.HasValue)
            {
                command.CommandTimeout = commandTimeoutSeconds.Value;
            }
            return await command.ExecuteScalarAsync(ct) is not int count || count > 0;
        }

        // Puts the session back as the next run expects it. The pool resets most of a session, but only when it uses the
        // connection again, and never the isolation level. PARSEONLY, FMTONLY and NOEXEC come first: with one of them on,
        // SQL Server answers the rollback with success and doesn't run it. The SELECT is read back: it
        // answers 1 only when everything above ran, and the session is the one that signed in. Not so when
        // - SHOWPLAN_XML or SHOWPLAN_TEXT is on: it can't be switched off in a batch with other statements, so the batch
        //   comes back as a plan, not as 1, and nothing in it ran (the transaction stays open);
        // - EXECUTE AS or SETUSER is on: SUSER_SNAME() is then another name than ORIGINAL_LOGIN(), and the pool couldn't
        //   reset such a session (the next run on it would fail, "the session is in the kill state"). The names, not
        //   SUSER_SID, because a contained database's user has a SID but ORIGINAL_LOGIN() has none for it.
        // Then the connection is closed instead of pooled, and the server rolls back.
        private const string EndSession =
            "SET PARSEONLY OFF; SET FMTONLY OFF; SET NOEXEC OFF; IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION; "
            + "SET TRANSACTION ISOLATION LEVEL READ COMMITTED; SELECT CASE WHEN SUSER_SNAME() = ORIGINAL_LOGIN() THEN 1 END";

        // Runs in every outcome, Stop and the run limits included: a cancelled batch leaves its transaction open too.
        // CancellationToken.None, because the run's token may be cancelled by then. When the connection is no longer
        // open, the server has already ended the session and rolled back.
        private async Task RollBackOpenTransactionAsync()
        {
            if (_connection.State != ConnectionState.Open)
            {
                return;
            }
            try
            {
                await using var command = new SqlCommand(EndSession, _connection)
                {
                    CommandTimeout = RollbackTimeoutSeconds
                };
                if (await command.ExecuteScalarAsync(CancellationToken.None) is 1)
                {
                    return;
                }
            }
            catch (Exception)
            {
                // Closed below.
            }
            // The rollback failed or took too long, or the session isn't back (see EndSession), so the transaction and its
            // locks may still be open. ClearPool marks this connection to be closed instead of pooled when the client
            // disposes it; the server then ends the session and rolls back. (It also closes the pool's idle connections for
            // the same connection string, which only costs their reopening.) Nothing is thrown: the run's own outcome is
            // what the user sees.
            SqlConnection.ClearPool(_connection);
        }

        // One wait for SQL Server while it runs a batch. The call blocks, so it gets a thread of its own: in the thread pool,
        // a few long runs would hold the threads every other request needs.
        // Turns an error SqlClient throws while it reads a batch into the batch's error, after the ones the batch raised
        // before it: class 17 to 19, which SqlClient doesn't send as events, and a timeout. Left alone: SqlClient's own
        // cancel error, and class 20 and up, which end the connection. After Stop or a run limit (the token is cancelled)
        // SqlClient reports the cancel in several ways, depending on where it arrived: here it is always the same one.
        private static async Task<T> InBatchAsync<T>(Func<T> read, SqlServerBatchErrors errors, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await Task.Factory.StartNew(read, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            }
            catch (Exception ex) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException("The run was stopped.", ex, ct);
            }
            catch (SqlException ex) when (ex.Class < 20 && !SqlServerErrorDescriber.IsCancellation(ex.Errors.Cast<SqlError>().Select(e => (e.Number, e.Class, e.State))))
            {
                throw errors.ToException(ex.Errors.Cast<SqlError>().Select(SqlServerBatchError.From));
            }
        }

        // SQL Server rates a message by a number (class 0 to 10 for these), not by a word like PostgreSQL's NOTICE or
        // WARNING, so every one is INFO (spec, errors and messages).
        internal const string NoticeSeverity = "INFO";

        // Where one message SQL Server sent while a batch ran goes: an error (class 11 and up) to the batch's errors; "The
        // statement has been terminated." under the error it follows, as SSMS shows it; anything else (PRINT, RAISERROR up
        // to 10, warnings such as "Null value is eliminated by an aggregate", "Changed database context to ...", SET
        // STATISTICS IO output) to the Messages tab. Runs inside SqlClient's read: it only adds and queues, never throws.
        internal static void OnServerMessage(SqlServerBatchError message, SqlServerBatchErrors errors, Action<string>? notice)
        {
            if (message.Class >= 11)
            {
                errors.Add(message);
                return;
            }
            if (message.Number == SqlServerBatchErrors.StatementTerminated && errors.TryAddFollowUp(message.Message))
            {
                return;
            }
            notice?.Invoke(message.Message);
        }

        // Stop and the run limits: cancels the command as long as the batch runs. The synchronous calls don't know the token.
        // Again and again, because a cancel that comes before SqlClient has sent the batch does nothing, and the batch would
        // then run without an end. On a task, so that whoever cancels the token (a Stop request) never waits for SqlClient.
        private sealed class StopOnCancel : IAsyncDisposable
        {
            private static readonly TimeSpan Again = TimeSpan.FromMilliseconds(100);

            private readonly SqlCommand _command;
            private readonly CancellationTokenSource _batchOver = new();
            private readonly CancellationTokenRegistration _registration;
            private Task _cancelling = Task.CompletedTask;

            public StopOnCancel(SqlCommand command, CancellationToken ct)
            {
                _command = command;
                _registration = ct.Register(() => _cancelling = Task.Run(CancelUntilOverAsync));
            }

            private async Task CancelUntilOverAsync()
            {
                while (!_batchOver.IsCancellationRequested)
                {
                    try
                    {
                        _command.Cancel();
                    }
                    catch (Exception)
                    {
                        // The batch is over or the connection is gone.
                    }
                    await Task.Delay(Again, _batchOver.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }

            // Returns when no cancel can come any more: what runs next on the connection (the rollback) must not get one.
            public async ValueTask DisposeAsync()
            {
                await _registration.DisposeAsync();
                await _batchOver.CancelAsync();
                await _cancelling;
                _batchOver.Dispose();
            }
        }

        private static async Task StopReaderAsync(SqlCommand command, SqlDataReader reader)
        {
            try
            {
                command.Cancel();
                await reader.DisposeAsync();
            }
            catch (SqlException ex) when (SqlServerErrorDescriber.IsCancellation(ex.Errors.Cast<SqlError>().Select(e => (e.Number, e.Class, e.State))))
            {
                // The cancel this method asked for: the result ends here on purpose, and the script goes on.
            }
            catch (OperationCanceledException)
            {
                // The same, as SqlClient reports it when the read was waiting.
            }
        }

        // The batch already failed or was stopped, and that exception is on its way to QueryExecution; this only stops
        // the server from going on with the batch and frees the reader (disposing it alone would read every remaining row).
        private static async Task AbandonReaderAsync(SqlCommand command, SqlDataReader reader)
        {
            try
            {
                command.Cancel();
                await reader.DisposeAsync();
            }
            catch (Exception)
            {
                // Whatever the cancel or the dispose throws must not replace the exception that brought us here.
            }
        }

        // How a column's values are read. SequentialAccess allows one read per value, so the way is chosen per column:
        // - Value: GetFieldValue<object>, then SqlServerCellValue (int, bigint, float, bit, datetime..., rowversion).
        // - Decimal, Money: as SqlDecimal and SqlMoney, since decimal(38) is more than a .NET decimal holds.
        // - Date: as DateOnly; SqlClient's DateTime would add a time.
        // - Variant: GetSqlValue, which keeps a sql_variant's decimal(38) too (GetValue overflows); at most 8,016 bytes.
        // - Text, Xml, Binary: in chunks when the value may be cut, whole otherwise.
        // BytesPerChar: what a character of the type takes as SQL Server sends it (2 for the n-types and xml).
        // CanBeLarge: the type can hold more than SmallValueBytes, so MaxRowBytes may cut it.
        internal enum ValueKind { Value, Decimal, Money, Date, Variant, Text, Xml, Binary }

        internal sealed record ColumnReader(ValueKind Kind, int BytesPerChar, bool CanBeLarge);

        // clrType null: a CLR type (hierarchyid, geometry, geography, a user's own), which SqlClient can turn into a value
        // only with Microsoft.SqlServer.Types (not open source, not shipped): read as its bytes (spec, cell values).
        // columnSize: characters for the text types, bytes otherwise; int.MaxValue (or about) for the max types.
        internal static ColumnReader ColumnReaderFor(Type? clrType, string typeName, int? columnSize)
        {
            if (clrType is null)
            {
                return new ColumnReader(ValueKind.Binary, 1, (columnSize ?? int.MaxValue) > SmallValueBytes);
            }
            var size = (long)(columnSize ?? int.MaxValue);
            return typeName switch
            {
                "decimal" or "numeric" => new ColumnReader(ValueKind.Decimal, 1, false),
                "money" or "smallmoney" => new ColumnReader(ValueKind.Money, 1, false),
                "date" => new ColumnReader(ValueKind.Date, 1, false),
                "sql_variant" => new ColumnReader(ValueKind.Variant, 1, false),
                "char" or "varchar" or "text" => new ColumnReader(ValueKind.Text, 1, size > SmallValueBytes),
                "nchar" or "nvarchar" or "ntext" => new ColumnReader(ValueKind.Text, 2, size * 2 > SmallValueBytes),
                "xml" => new ColumnReader(ValueKind.Xml, 2, true),
                "binary" or "varbinary" or "image" => new ColumnReader(ValueKind.Binary, 1, size > SmallValueBytes),
                _ => new ColumnReader(ValueKind.Value, 1, false),
            };
        }

        // The shared mapper, corrected where SQL Server knows better: json is Json (SqlClient gives a string), time is a
        // time of day (SqlClient gives a TimeSpan, which the mapper calls Other), vector is Other, a CLR type is Binary.
        internal static DbTypeCategory CategoryOf(Type? clrType, string typeName) => typeName switch
        {
            "json" => DbTypeCategory.Json,
            "time" => DbTypeCategory.DateTime,
            "vector" => DbTypeCategory.Other,
            _ when clrType is null => DbTypeCategory.Binary,
            _ => DbTypeCategories.FromClrType(clrType)
        };

        // A CLR type arrives as database.schema.name (smoke.sys.hierarchyid); the grid shows the name, as SSMS does.
        internal static string DisplayTypeName(string typeName)
        {
            var dot = typeName.LastIndexOf('.');
            return dot < 0 ? typeName : typeName[(dot + 1)..];
        }

        // The next rows of a result set. IsLast: nothing more is to be read, because the result set has ended or the row limit
        // was reached (LimitReached: there were more rows).
        private sealed record RowPage(List<object?[]> Rows, bool IsLast, bool LimitReached);

        private static RowPage ReadPage(SqlDataReader reader, ColumnReader[] columns, int batchSize, long? rowsLeft, int? maxRowBytes, CancellationToken ct)
        {
            var rows = new List<object?[]>(batchSize);
            long bytes = 0;
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var (row, rowBytes) = ReadRow(reader, columns, maxRowBytes, ct);
                rows.Add(row);
                bytes += rowBytes;
                if (rows.Count >= rowsLeft)
                {
                    return new RowPage(rows, IsLast: true, LimitReached: reader.Read());
                }
                if (rows.Count == batchSize || bytes >= BatchTargetBytes)
                {
                    return new RowPage(rows, IsLast: false, LimitReached: false);
                }
            }
            return new RowPage(rows, IsLast: true, LimitReached: false);
        }

        private static long SkipRows(SqlDataReader reader, CancellationToken ct)
        {
            long skipped = 0;
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                skipped++;
            }
            return skipped;
        }

        private static (object?[] Row, long Bytes) ReadRow(
            SqlDataReader reader, ColumnReader[] columns, int? maxRowBytes, CancellationToken ct)
        {
            var row = new object?[columns.Length];
            long rowBytes = 0;
            for (var i = 0; i < columns.Length; i++)
            {
                if (reader.IsDBNull(i))
                {
                    continue;
                }

                var column = columns[i];
                long? cutAbove = maxRowBytes.HasValue && column.CanBeLarge
                    ? Math.Max(SmallValueBytes, maxRowBytes.Value - rowBytes)
                    : null;
                var (value, bytes) = column.Kind switch
                {
                    ValueKind.Text => cutAbove is { } textLimit
                        ? ReadText(ReadFrom(reader.GetTextReader(i)), column.BytesPerChar, textLimit, ct)
                        : Whole(reader.GetFieldValue<string>(i), column.BytesPerChar),
                    ValueKind.Xml => cutAbove is { } xmlLimit
                        ? ReadText(ReadChars(reader, i), column.BytesPerChar, xmlLimit, ct)
                        : Whole(reader.GetFieldValue<string>(i), column.BytesPerChar),
                    // Always through GetStream: GetFieldValue<byte[]> on a CLR type (hierarchyid, geometry, geography)
                    // loads Microsoft.SqlServer.Types, which the app doesn't ship; GetStream reads the raw bytes.
                    ValueKind.Binary => ReadBinary(ReadFrom(reader.GetStream(i)), cutAbove ?? long.MaxValue, ct),
                    ValueKind.Decimal => Fixed(reader.GetFieldValue<SqlDecimal>(i)),
                    ValueKind.Money => Fixed(reader.GetFieldValue<SqlMoney>(i)),
                    ValueKind.Date => Fixed(reader.GetFieldValue<DateOnly>(i)),
                    ValueKind.Variant => Variant(reader.GetSqlValue(i)),
                    _ => Fixed(reader.GetFieldValue<object>(i)),
                };
                row[i] = value;
                rowBytes += bytes;
            }
            return (row, rowBytes);
        }

        private static (object? Value, long Bytes) Whole(string text, int bytesPerChar) => (text, (long)text.Length * bytesPerChar);
        private static (object? Value, long Bytes) Fixed(object value) => (SqlServerCellValue.From(value), FixedValueBytes);
        private static (object? Value, long Bytes) Variant(object value) => SqlServerCellValue.From(value) switch
        {
            string text => (text, value is SqlString ? text.Length * 2L : FixedValueBytes),
            var other => (other, value is SqlBinary binary ? binary.Length : FixedValueBytes)
        };

        private static Func<char[], int> ReadFrom(TextReader text)
            => buffer => text.Read(buffer, 0, buffer.Length);

        private static Func<byte[], int> ReadFrom(Stream stream)
            => buffer => stream.Read(buffer, 0, buffer.Length);

        private static Func<char[], int> ReadChars(SqlDataReader reader, int ordinal)
        {
            long offset = 0;
            return buffer =>
            {
                var count = (int)reader.GetChars(ordinal, offset, buffer, 0, buffer.Length);
                offset += count;
                return count;
            };
        }

        internal static (object? Value, long Bytes) ReadText(
            Func<char[], int> read, int bytesPerChar, long cutAbove, CancellationToken ct)
        {
            var kept = new StringBuilder();
            var buffer = new char[ChunkSize];
            long chars = 0;
            var cut = false;
            int count;
            while ((count = read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                chars += count;
                if (cut)
                {
                    continue;
                }
                kept.Append(buffer, 0, count);
                if (chars * bytesPerChar > cutAbove)
                {
                    cut = true;
                    kept.Length = Math.Min(kept.Length, CutCellText.PreviewChars);
                }
            }

            if (!cut)
            {
                return (kept.ToString(), chars * bytesPerChar);
            }
            if (kept.Length > 0 && char.IsHighSurrogate(kept[^1]))
            {
                kept.Length--;
            }
            var text = CutCellText.For(kept.ToString(), chars * bytesPerChar);
            return (text, text.Length);
        }

        internal static (object? Value, long Bytes) ReadBinary(
            Func<byte[], int> read, long cutAbove, CancellationToken ct)
        {
            var kept = new MemoryStream();
            var buffer = new byte[ChunkSize];
            long total = 0;
            var cut = false;
            int count;
            while ((count = read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                total += count;
                if (cut)
                {
                    continue;
                }
                kept.Write(buffer, 0, count);
                if (total > cutAbove)
                {
                    cut = true;
                    kept = new MemoryStream();
                }
            }

            if (!cut)
            {
                return (SqlServerCellValue.From(kept.ToArray()), total);
            }
            var text = CutCellText.For(null, total);
            return (text, text.Length);
        }
    }
}

using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.SharedKernel;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Violations;
using MDBNavigator.Workbench.Application.Queries.RunQuery;
using Microsoft.Extensions.Logging;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;

namespace MDBNavigator.Workbench.Application.Queries
{
    // One run of a script, on a worker and in the worker's own scope: opens the database, streams the result to the
    // browser, and always ends with exactly one CommandFinished message.
    public class QueryExecution
    {
        private readonly IDatabaseConnector _connector;
        private readonly IBatchNotifier _notifier;
        private readonly ICommandExecutionRegistry _registry;
        private readonly QueryExecutionOptions _options;
        private readonly ILogger<QueryExecution> _logger;
        private readonly IDatabaseErrorDescriber? _errorDescriber;
        // Only in the public demo, which counts refused actions against a guest.
        private readonly IViolationRecorder? _violations;

        // Added to the error of the run whose refusal ended the session (the public demo's limit of refused actions).
        public const string SessionEndedNote = "\n\nThis session has ended after too many refused actions.";

        // Notices sent to the browser per run. A loop that raises a million of them must not flood the hub; the rest are
        // counted and reported in one last entry.
        public const int MaxNotices = 1000;

        public QueryExecution(IDatabaseConnector connector, IBatchNotifier notifier, ICommandExecutionRegistry registry,
            QueryExecutionOptions options, ILogger<QueryExecution> logger, IDatabaseErrorDescriber? errorDescriber = null,
            IViolationRecorder? violations = null)
        {
            _connector = connector;
            _notifier = notifier;
            _registry = registry;
            _options = options;
            _logger = logger;
            _errorDescriber = errorDescriber;
            _violations = violations;
        }

        // stoppingToken: the application is shutting down. cancellation: the user's Cancel, or a disconnect.
        public async Task RunAsync(RunQueryCommand command, CancellationTokenSource cancellation, CancellationToken stoppingToken)
        {
            // The run's own limits (MaxRunSeconds, MaxRowsPerRun) stop it through this token, like a Cancel, so the
            // database stops the statement at once. The outcome tells them apart from the user's Cancel.
            using var runLimit = new CancellationTokenSource();
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, cancellation.Token, runLimit.Token);
            if (_options.MaxRunSeconds > 0)
            {
                runLimit.CancelAfter(TimeSpan.FromSeconds(_options.MaxRunSeconds));
            }

            var rowLimitReached = false;
            var stopwatch = Stopwatch.StartNew();
            var stats = new QueryStreamStats();
            var status = CommandExecutionStatus.Completed;
            string? error = null;
            int? errorOffset = null;
            string? errorCode = null;
            StatementStarted? current = null;
            // What the server refused, if anything; a mistake in the SQL is not counted.
            ViolationKind? violation = null;

            // What the database says while a statement runs (RAISE NOTICE, warnings) arrives on the thread that reads
            // the connection, which must not wait for the hub. It only queues; a pump task sends, so notices reach the
            // browser while the statement is still running. Plan runs have none.
            var notices = command.Plan == QueryPlanMode.None
                ? Channel.CreateUnbounded<QueryNotice>(new UnboundedChannelOptions { SingleReader = true })
                : null;
            var noticeCount = 0;
            var noticePump = notices is null ? Task.CompletedTask : PumpNoticesAsync(notices.Reader, command);

            bool StoppedByLimit() =>
                runLimit.IsCancellationRequested && !cancellation.IsCancellationRequested && !stoppingToken.IsCancellationRequested;

            // Kept past the database's own end: what its server still does decides when the run's place is free.
            IQueryRunner? runner = null;

            try
            {
                linkedCts.Token.ThrowIfCancellationRequested();

                await using var database = await _connector
                    .OpenAsync(command.SessionId, command.ConnectionId, command.DatabaseName, linkedCts.Token);
                runner = database.Queries;

                if (_options.MaxRunSeconds > 0)
                {
                    database.Queries.LimitRun(TimeSpan.FromSeconds(_options.MaxRunSeconds) - stopwatch.Elapsed);
                }

                // A plan run asks the provider for the plan of one statement; everything after this (limits, the
                // stream, the outcome) is the same as for any run.
                var stream = command.Plan == QueryPlanMode.None
                    ? database.Queries.StreamQuery(
                        command.CmdQuery,
                        _options.BatchSize,
                        commandTimeoutSeconds: _options.CommandTimeoutSeconds,
                        maxRowsPerResultSet: _options.MaxRowsPerResultSet > 0 ? _options.MaxRowsPerResultSet : null,
                        maxRowBytes: _options.MaxRowBytes > 0 ? _options.MaxRowBytes : null,
                        stats: stats,
                        onNotice: notice =>
                        {
                            // Counts and queues, nothing else: no await, no throw (it runs inside the read loop).
                            // Once a limit has stopped the run nothing more goes to the browser, as in the loop below;
                            // nor is it counted as "not shown". What became of the changes (IsOutcome) is always told.
                            if (notice.IsOutcome || (!runLimit.IsCancellationRequested && Interlocked.Increment(ref noticeCount) <= MaxNotices))
                            {
                                notices!.Writer.TryWrite(notice);
                            }
                        },
                        ct: linkedCts.Token)
                    : database.Queries.StreamPlan(
                        command.CmdQuery,
                        analyze: command.Plan == QueryPlanMode.Analyze,
                        commandTimeoutSeconds: _options.CommandTimeoutSeconds,
                        maxRowBytes: _options.MaxRowBytes > 0 ? _options.MaxRowBytes : null,
                        ct: linkedCts.Token);

                await foreach (var item in stream)
                {
                    // Once a limit has stopped the run, nothing more goes to the browser. The stream then ends with an
                    // exception at its next read or statement (PostgresQueryRunner). Never break out of the loop
                    // instead: that would dispose the reader, which reads every remaining row first.
                    // One exception: a statement that had saved its changes by then is reported.
                    if (runLimit.IsCancellationRequested && item is not StatementFinished { IsAfterStop: true })
                    {
                        continue;
                    }

                    switch (item)
                    {
                        case StatementStarted started:
                            current = started;
                            await _notifier.SendStatementStarted(new StatementStartedDto
                            {
                                ExecutionId = command.ExecutionId,
                                StatementIndex = started.StatementIndex,
                                StatementCount = started.StatementCount,
                                Line = started.Line
                            }, command.SessionId);
                            break;
                        case StatementFinished finished:
                            await _notifier.SendStatementFinished(new StatementFinishedDto
                            {
                                ExecutionId = command.ExecutionId,
                                StatementIndex = finished.StatementIndex,
                                Line = finished.Line,
                                Offset = finished.Offset,
                                RowCount = finished.RowCount,
                                ResultSetCount = finished.ResultSetCount,
                                RecordsAffected = finished.RecordsAffected,
                                ElapsedMs = finished.ElapsedMs
                            }, command.SessionId);
                            break;
                        case QueryBatch batch:
                            await _notifier.SendBatchCommandResult(ToDto(command, batch), command.SessionId);
                            // More than the limit, not the limit itself: one result of exactly MaxRowsPerResultSet rows
                            // is complete. The batch that crosses it has been sent.
                            if (_options.MaxRowsPerRun > 0 && stats.RowCount > _options.MaxRowsPerRun)
                            {
                                rowLimitReached = true;
                                runLimit.Cancel();
                            }
                            break;
                    }
                }
            }
            catch (ChangesKeptException ex)
            {
                // Explain Analyze may have left changes behind. Before the next catch, which would only say "Cancelled": the
                // user must learn it also after Stop or the time limit. Two cases: Explain Analyze, and a statement of MySQL, MariaDB,
                // SQLite or Oracle that didn't stop (the run was given up), or a commit that Oracle didn't confirm. The second also ends
                // at the run's row limit, so the reason names the limit that did it.
                _logger.LogWarning("Query execution {ExecutionId} may have kept changes: {Error}", command.ExecutionId, LoggedError.Summary(ex));
                status = CommandExecutionStatus.Failed;
                string? reason;
                if (StoppedByLimit())
                {
                    reason = rowLimitReached ? RowLimitMessage() : TimeLimitMessage();
                    violation = ViolationKind.LimitReached;
                }
                else if (linkedCts.IsCancellationRequested)
                {
                    reason = "Stopped.";
                }
                else if (ex.InnerException is { } inner)
                {
                    reason = _errorDescriber?.Describe(inner) ?? inner.Message;
                    errorOffset = current is null ? null : _errorDescriber?.OffsetInScript(inner, command.CmdQuery, current);
                    violation = ToViolation(inner);
                }
                else
                {
                    reason = null;
                }
                error = reason is null ? ex.Message : $"{reason}\n{ex.Message}";
            }
            catch (Exception) when (linkedCts.IsCancellationRequested)
            {
                if (StoppedByLimit())
                {
                    // One of this server's limits, not the user: a failure with the reason, shown in the Error tab.
                    status = CommandExecutionStatus.Failed;
                    error = AtStatement(rowLimitReached ? RowLimitMessage() : TimeLimitMessage(), current);
                    violation = ViolationKind.LimitReached;
                    _logger.LogInformation("Query execution {ExecutionId} stopped at the run's {Limit} limit",
                        command.ExecutionId, rowLimitReached ? "row" : "time");
                }
                else
                {
                    // The token decides, not the exception: once it is cancelled, whatever the driver throws (OperationCanceledException,
                    // or its own error for a cancelled command, see IDatabaseErrorDescriber.IsCancellation) ends the run as Cancelled.
                    // The exception alone can't tell a Stop from a statement timeout.
                    status = CommandExecutionStatus.Cancelled;
                }
            }
            catch (Exception ex) when (ex is DbException or NotConnectedException or ConnectionNotAllowedException or InvalidScriptException or FeatureNotAvailableException)
            {
                // An error in the user's SQL (syntax, missing table, constraint...), an expired connection, a
                // host the connection guard now refuses (its name resolves elsewhere), or a script that can't be
                // explained as asked (InvalidScriptException; its message is for the user), or a feature the server type
                // doesn't have (FeatureNotAvailableException; the UI doesn't offer it) is expected, not a server fault.
                _logger.LogWarning("Query execution {ExecutionId} failed: {Error}", command.ExecutionId, LoggedError.Summary(ex));
                status = CommandExecutionStatus.Failed;
                // The provider's describer adds the server's detail/hint (e.g. which objects block a DROP).
                error = AtStatement(_errorDescriber?.Describe(ex) ?? ex.Message, current);
                // Only while a statement was running; the describer answers null for anything but a database error with a place.
                if (current is not null)
                {
                    errorOffset = _errorDescriber?.OffsetInScript(ex, command.CmdQuery, current);
                }
                violation = ToViolation(ex);
                // The browser offers to reconnect instead of only showing the message.
                if (ex is NotConnectedException)
                {
                    errorCode = NotConnectedException.Code;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("Query execution {ExecutionId} failed unexpectedly: {Error}", command.ExecutionId, LoggedError.Details(ex));
                status = CommandExecutionStatus.Failed;
                error = AtStatement(ex.Message, current);
            }
            finally
            {
                _registry.Complete(command.SessionId, command.ExecutionId, cancellation, runner?.ServerWork);
            }

            // In every outcome (completed, failed, cancelled, a limit), and before CommandFinished: the notices the
            // statement raised before it failed are still shown, and the browser sees them ahead of the end of the run.
            if (notices is not null)
            {
                notices.Writer.Complete();
                await noticePump;
                if (noticeCount > MaxNotices)
                {
                    await SendNoticeSafelyAsync(new NoticeDto
                    {
                        ExecutionId = command.ExecutionId,
                        StatementIndex = current?.StatementIndex ?? 0,
                        Severity = "INFO",
                        Message = string.Create(CultureInfo.InvariantCulture, $"{noticeCount - MaxNotices:N0} more notices were not shown.")
                    }, command.SessionId);
                }
            }

            // After the run is completed in the registry: ending the session deletes the account, which stops its runs.
            if (violation is { } kind && _violations is not null
                && await _violations.RecordAsync(SessionKey.UserIdOf(command.SessionId), kind))
            {
                error += SessionEndedNote;
            }

            await _notifier.SendCommandFinished(new CommandFinishedDto
            {
                ExecutionId = command.ExecutionId,
                Status = status,
                RowCount = stats.RowCount,
                RecordsAffected = stats.RecordsAffected,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                Truncated = stats.Truncated,
                Error = error,
                ErrorOffset = errorOffset,
                ErrorCode = errorCode,
                ChangedObjects = stats.ChangedObjects.Count > 0 ? [.. stats.ChangedObjects] : null
            }, command.SessionId);
        }

        // Sends the queued notices in order until the channel is completed. A notice the hub can't take (the browser is
        // gone) ends the pump: it is logged without the notice, which can hold data, and never fails the run.
        private async Task PumpNoticesAsync(ChannelReader<QueryNotice> reader, RunQueryCommand command)
        {
            try
            {
                await foreach (var notice in reader.ReadAllAsync())
                {
                    await _notifier.SendNotice(new NoticeDto
                    {
                        ExecutionId = command.ExecutionId,
                        StatementIndex = notice.StatementIndex,
                        Severity = notice.Severity,
                        Message = notice.Message,
                        Detail = notice.Detail,
                        Hint = notice.Hint
                    }, command.SessionId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Query execution {ExecutionId} could not send its notices: {Error}", command.ExecutionId, ex.GetType().Name);
            }
        }

        private async Task SendNoticeSafelyAsync(NoticeDto notice, string sessionId)
        {
            try
            {
                await _notifier.SendNotice(notice, sessionId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Query execution {ExecutionId} could not send its notices: {Error}", notice.ExecutionId, ex.GetType().Name);
            }
        }

        // Refused on purpose (rights, the guard, the database's limits); not an expired connection or a mistake.
        private ViolationKind? ToViolation(Exception ex) => ex switch
        {
            ConnectionNotAllowedException => ViolationKind.ConnectionRefused,
            DbException => _errorDescriber?.Classify(ex) switch
            {
                DatabaseErrorKind.PermissionDenied => ViolationKind.PermissionDenied,
                DatabaseErrorKind.LimitReached => ViolationKind.LimitReached,
                _ => null
            },
            _ => null
        };

        private static DatabaseCommandBatchResultDto ToDto(RunQueryCommand command, QueryBatch batch) => new()
        {
            Id = $"{command.ExecutionId}_{batch.ResultSetIndex}",
            ExecutionId = command.ExecutionId,
            Index = batch.BatchIndex,
            ResultSetIndex = batch.ResultSetIndex,
            StatementIndex = batch.StatementIndex,
            IsFirstBatch = batch.IsFirstBatch,
            IsLastBatch = batch.IsLastBatch,
            Fields = batch.Columns?.Select((c, i) => new DatabaseCommandResultFieldDto
            {
                Index = i,
                FieldName = c.Name,
                Category = c.Category,
                DataTypeName = c.DataTypeName
            }),
            Rows = batch.Rows,
            Truncated = batch.Truncated,
            SkippingRest = batch.SkippingRest
        };

        private string TimeLimitMessage() =>
            string.Create(CultureInfo.InvariantCulture,
                $"Stopped after {_options.MaxRunSeconds} seconds, this server's time limit for one run.");

        private string RowLimitMessage() =>
            string.Create(CultureInfo.InvariantCulture,
                $"Stopped after more than {_options.MaxRowsPerRun:N0} rows in total, this server's row limit for one run; the rest of the script was not run.");

        // A script's error says which statement failed; a single statement needs no such hint.
        private static string AtStatement(string error, StatementStarted? statement) =>
            statement is { StatementCount: > 1 }
                ? $"Statement {statement.StatementIndex + 1} of {statement.StatementCount} (line {statement.Line}): {error}"
                : error;
    }
}

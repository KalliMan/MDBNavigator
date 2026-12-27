using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Diagnostics;
using System.Runtime.CompilerServices;
// Reads one row, once.
using RowReader = System.Func<(object?[] Row, long Bytes)>;

namespace MDBNavigator.Providers.MongoDb
{
    // Runs a script command by command and streams what they answer, as PostgresQueryRunner does. The script is read as a whole first
    // (MongoScript), so a mistake anywhere in it means that nothing of it runs; so does a command that this connection or this server must
    // not get. What the server itself refuses later doesn't take back the commands before it: each is a transaction of its own at most.
    // Each command that returns something has one result set. Documents become rows with a column for each of their fields (MongoColumns).
    // Plans come as one document from explain(), so StreamPlan stays a feature this server type doesn't have.
    internal sealed class MongoQueryRunner : IQueryRunner
    {
        internal const string OnlyReading = "This command changes something, and this connection may only read. Nothing was run.";
        internal const string OnlyReadingPipeline = "$out and $merge write the result of a pipeline into a collection, and this connection may only read. Nothing was run.";
        internal const string NoCollation = "FerretDB doesn't use a collation: it compares and sorts texts by their bytes.";
        internal const string Unreadable = "A document of the result can't be read. It holds something that this app doesn't know.";

        // The rows of one answer of the server, each for the caller to read: reading one teaches MongoColumns its fields, so a row that isn't
        // shown, or belongs to the next batch, must not be read yet. HasMore: another answer follows.
        private sealed record Answer(IEnumerable<RowReader> Rows, bool HasMore = false);

        // How long the app looks whether a collection is there. Nobody waits longer for a word that only helps.
        private const int LookTimeMs = 1000;
        private static readonly TimeSpan LookTime = TimeSpan.FromSeconds(3);

        // A batch is sent before it has all its rows when it is this large.
        private const int BatchTargetBytes = 1024 * 1024;

        private readonly IMongoDatabase _database;
        // Null: this connection may only read.
        private readonly MongoWriter? _writer;
        private readonly bool _isFerretDb;
        private readonly TimeProvider _clock;
        private readonly MongoTimeLimit _time;
        private readonly MongoLeftBehind _left = new();
        // The collections this run has looked for, and whether they are there.
        private readonly Dictionary<string, bool> _looked = new(StringComparer.Ordinal);

        public MongoQueryRunner(IMongoDatabase database, MongoWriter? writer, MongoServerInfo server, TimeProvider clock)
        {
            _database = database;
            _writer = writer;
            _isFerretDb = server.IsFerretDb;
            _clock = clock;
            _time = new MongoTimeLimit(server.IsFerretDb, clock);
        }

        public void LimitRun(TimeSpan timeLeft) => _time.StartRun(timeLeft);

        public Task ServerWork => _left.All;

        public async IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
            int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var read = MongoScript.Read(script);
            if ((read.Failure ?? Refusal(read.Statements, mayWrite: _writer is not null, _isFerretDb)) is { } failure)
            {
                yield return failure.Statement;
                throw failure.Error;
            }

            for (var index = 0; index < read.Statements.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var statement = read.Statements[index];
                var started = StartOf(read.Statements, index);
                yield return started;

                if (statement.Command.Writes)
                {
                    var write = MongoWriteCommand.From(statement.Command, _writer!.DatabaseName);
                    // It may make one.
                    _looked.Clear();
                    _time.StartStatement(write.MaxTimeMs, commandTimeoutSeconds);
                    var writing = Stopwatch.StartNew();
                    var answer = await WriteAsync(write, started, stats, ct);
                    if (answer.Notice is { } notice)
                    {
                        onNotice?.Invoke(new QueryNotice(index, "INFO", notice, null, null));
                    }
                    var batch = RowOf(answer, index, maxRowBytes ?? long.MaxValue);
                    if (stats is not null)
                    {
                        stats.RowCount += batch.Rows.Count;
                    }
                    yield return batch;
                    yield return new StatementFinished
                    {
                        StatementIndex = index,
                        Line = statement.Line,
                        Offset = statement.Offset,
                        RowCount = batch.Rows.Count,
                        ResultSetCount = 1,
                        RecordsAffected = answer.RecordsAffected,
                        ElapsedMs = writing.ElapsedMilliseconds,
                        // Stopped by now, and still done.
                        IsAfterStop = ct.IsCancellationRequested
                    };
                    continue;
                }

                var command = MongoReadCommand.From(statement.Command, batchSize, maxRowsPerResultSet);
                if (command.UsesCollation && _isFerretDb)
                {
                    onNotice?.Invoke(new QueryNotice(index, "WARNING", NoCollation, null, null));
                }
                _time.StartStatement(command.MaxTimeMs, commandTimeoutSeconds);
                var stopwatch = Stopwatch.StartNew();
                long rowCount = 0;
                var hasFound = false;
                await foreach (var batch in StreamResultAsync(command, index, batchSize, maxRowsPerResultSet, maxRowBytes ?? long.MaxValue, ct))
                {
                    rowCount += batch.Rows.Count;
                    hasFound |= batch.Rows.Any(row => !command.IsCount || row[0] is not 0L);
                    if (stats is not null)
                    {
                        stats.RowCount += batch.Rows.Count;
                        stats.Truncated |= batch.Truncated;
                    }
                    yield return batch;
                }
                if (!hasFound && command.Collection is { } name && !await IsThereAsync(name, ct))
                {
                    onNotice?.Invoke(new QueryNotice(index, "INFO", NoSuchCollection(name), null, null));
                }
                yield return new StatementFinished
                {
                    StatementIndex = index,
                    Line = statement.Line,
                    Offset = statement.Offset,
                    RowCount = rowCount,
                    ResultSetCount = 1,
                    RecordsAffected = -1,
                    ElapsedMs = stopwatch.ElapsedMilliseconds
                };
            }
        }

        public IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MongoDB, DatabaseFeature.Plan);

        private static StatementStarted StartOf(IReadOnlyList<MongoStatement> statements, int index)
            => new() { StatementIndex = index, StatementCount = statements.Count, Line = statements[index].Line, Offset = statements[index].Offset };

        // Before anything runs, as a mistake in the text. What may not be written comes first: the public demo counts that.
        internal static MongoScriptFailure? Refusal(IReadOnlyList<MongoStatement> statements, bool mayWrite, bool isFerretDb)
        {
            return (!mayWrite ? First(command => !command.Writes ? null : command is MongoAggregate ? OnlyReadingPipeline : OnlyReading, isRefusal: true) : null)
                ?? (isFerretDb ? First(command => command.FerretDbRefusal, isRefusal: false) : null);

            MongoScriptFailure? First(Func<MongoCommand, string?> refusalOf, bool isRefusal)
            {
                for (var index = 0; index < statements.Count; index++)
                {
                    if (refusalOf(statements[index].Command) is { } refusal)
                    {
                        return new(StartOf(statements, index), new MongoScriptException(refusal, statements[index].Offset, isRefusal));
                    }
                }
                return null;
            }
        }

        // ---- Writing ----

        // Throws what the server refused, with what is known about the work done until then. When nobody knows whether it was done:
        // ChangesKeptException, which the user sees also after Stop.
        private async Task<MongoWriteAnswer> WriteAsync(MongoWriteCommand write, StatementStarted statement, QueryStreamStats? stats, CancellationToken ct)
        {
            if (_time.Next() is { } maxTimeMs)
            {
                write.Command["maxTimeMS"] = maxTimeMs;
            }
            using var session = await MongoErrors.Run(() => _writer!.StartSessionAsync(ct));
            // From here on it may be done.
            ct.ThrowIfCancellationRequested();
            stats?.ChangedObjects.UnionWith(write.Changes);
            MongoWriteAnswer answer;
            try
            {
                answer = await MeasuredAsync(limited => SendAsync(session, write, limited), ct);
            }
            catch (Exception ex) when (ex is MongoDatabaseException or OperationCanceledException)
            {
                var error = ex is MongoDatabaseException { Hint: MongoErrorHints.DuplicatesInTheWay } duplicates && write.DuplicatesHint is { } hint ? duplicates.WithHint(hint)
                    : ex as MongoDatabaseException;
                // Nobody waits any more, or no answer came: whether it was done, nobody knows.
                if (!write.IsPlan && (ct.IsCancellationRequested || error is null or { Code: 0, Message: not (MongoErrors.TooBusy or MongoErrors.TooOld) }))
                {
                    var isEnded = !_isFerretDb && await _writer!.EndAsync(session);
                    // Always with the error behind it: without one the log would take this text, and it names the collection.
                    throw new ChangesKeptException(MongoWriteTexts.NoAnswer(write, statement, _isFerretDb, isEnded), Explained(error) ?? ex);
                }
                if (write.InParts && !_isFerretDb && MongoErrors.IsInterruption(error?.Code ?? 0))
                {
                    throw new ChangesKeptException(MongoWriteTexts.Ended(write, statement), Explained(error));
                }
                if (error is null)
                {
                    throw;
                }
                // $merge writes while it reads, and its error says no more than that of a command that did nothing.
                throw write.InParts && !_isFerretDb && write.Command.Contains("aggregate") && !MongoErrorHints.IsFoundBeforeWork(error)
                    ? error.With(MongoWriteTexts.PartStays) : Explained(error)!;
            }
            if (stats is not null && answer.RecordsAffected >= 0)
            {
                stats.RecordsAffected = (int)Math.Min((long)Math.Max(stats.RecordsAffected, 0) + answer.RecordsAffected, int.MaxValue);
            }
            return answer.Error is not { } failure ? answer
                // FerretDB says here that the time was up, and has taken everything back.
                : throw (IsTimeLimit(failure) ? _time.Explain(new MongoDatabaseException(failure.Message, MongoErrors.MaxTimeMSExpired, failure.CodeName))
                    : answer.Rest is { } rest ? failure.With(rest)
                    : write.InParts && !_isFerretDb && !MongoErrorHints.IsFoundBeforeWork(failure) ? failure.With(MongoWriteTexts.PartStays) : failure);
        }

        // Reads the answer too: one that can't be read says nothing about the work either.
        private async Task<MongoWriteAnswer> SendAsync(IClientSessionHandle session, MongoWriteCommand write, CancellationToken ct)
        {
            try
            {
                using var answer = await _writer!.RunAsync(session, write.Command, write.InAdmin, ct);
                return write.Read(answer);
            }
            catch (MongoWriteConcernException ex)
            {
                using var answer = MongoWriteAnswer.Raw(ex.Result);
                var read = write.Read(answer);
                return read.Error is not null ? read : read with { Error = MongoErrors.FromServer(ex.Result["writeConcernError"].AsBsonDocument), Rest = MongoWriteAnswer.NotConfirmed };
            }
        }

        // 50, and what FerretDB says inside an answer.
        private bool IsTimeLimit(MongoDatabaseException error)
            => error.Code == MongoErrors.MaxTimeMSExpired || (_isFerretDb && error.Message.Contains("statement timeout", StringComparison.Ordinal));

        private MongoDatabaseException? Explained(MongoDatabaseException? error) => error is { Code: MongoErrors.MaxTimeMSExpired } ? _time.Explain(error) : error;

        // The one row of a write; none when no document was found.
        private static QueryBatch RowOf(MongoWriteAnswer answer, int index, long maxRowBytes)
        {
            var columns = new MongoColumns();
            using var row = answer.Row;
            List<object?[]> rows = row is null ? [] : [Readable(() => columns.Read(row.Slice, maxRowBytes, answer.IsServerAnswer)).Row];
            return new QueryBatch { StatementIndex = index, ResultSetIndex = index, IsFirstBatch = true, IsLastBatch = true, BatchIndex = 0, Columns = columns.TakeChanged(), Rows = rows };
        }

        // ---- Reading ----

        internal static string NoSuchCollection(string name)
            => $"There is no collection {MongoWords.Quoted(name)} in this database, so nothing was found. Capital and small letters count in its name.";

        // Asked only after a command that found nothing: for both servers a collection that isn't there is an empty one, and a slip of the
        // pen in its name shows nowhere else. One small question, once for each name. True also when there is no answer.
        private async Task<bool> IsThereAsync(string collection, CancellationToken ct)
        {
            if (!_looked.TryGetValue(collection, out var isThere))
            {
                var command = MongoSchemaReader.ListCommand(new BsonDocument("name", collection)).Add("maxTimeMS", LookTimeMs);
                try
                {
                    isThere = await MongoPatience.WithinAsync(LookTime, _clock,
                        limited => MongoErrors.Run(async () => (await MongoCursor.ReadAllAsync(_database, command, _isFerretDb, limited)).Count > 0), ct);
                }
                catch (MongoDatabaseException)
                {
                    isThere = true;
                }
                _looked.Add(collection, isThere);
            }
            return isThere;
        }

        // The one result set of a statement, so its number in the run is the statement's.
        // A batch goes out when it is full and another row comes, and at the end of each answer of the server: the next one can take long.
        private async IAsyncEnumerable<QueryBatch> StreamResultAsync(MongoReadCommand command, int index, int batchSize, int? maxRows, long maxRowBytes,
            [EnumeratorCancellation] CancellationToken ct)
        {
            var columns = new MongoColumns();
            var rows = new List<object?[]>();
            long bytes = 0;
            long count = 0;
            var batchIndex = 0;
            var truncated = false;

            QueryBatch Take(bool isLast)
            {
                var batch = new QueryBatch
                {
                    StatementIndex = index,
                    ResultSetIndex = index,
                    IsFirstBatch = batchIndex == 0,
                    IsLastBatch = isLast,
                    BatchIndex = batchIndex++,
                    Columns = columns.TakeChanged(),
                    Rows = rows,
                    Truncated = truncated
                };
                rows = [];
                bytes = 0;
                return batch;
            }

            await foreach (var answer in ReadAsync(command, columns, maxRowBytes, batchSize, ct))
            {
                foreach (var next in Rows(answer))
                {
                    if (count == maxRows)
                    {
                        truncated = true;
                        break;
                    }
                    if (rows.Count == batchSize || bytes >= BatchTargetBytes)
                    {
                        yield return Take(isLast: false);
                        ct.ThrowIfCancellationRequested();
                    }
                    var (row, size) = Readable(next);
                    rows.Add(row);
                    bytes += size;
                    count++;
                }
                if (truncated)
                {
                    break;
                }
                if (answer.HasMore && rows.Count > 0)
                {
                    yield return Take(isLast: false);
                }
            }
            yield return Take(isLast: true);
        }

        private async IAsyncEnumerable<Answer> ReadAsync(MongoReadCommand command, MongoColumns columns, long maxRowBytes, int batchSize,
            [EnumeratorCancellation] CancellationToken ct)
        {
            if (_time.Next() is { } maxTimeMs)
            {
                command.Command["maxTimeMS"] = maxTimeMs;
            }
            switch (command.Answer)
            {
                case MongoReadCommand.Kind.Count:
                    var estimate = await CallAsync(async limited =>
                    {
                        using var answer = await MongoCommands.RunRawAsync(_database, null, command.Command, limited);
                        return answer["n"].ToInt64();
                    }, ct);
                    yield return new([() => columns.ReadValue(MongoReadCommand.CountColumn, estimate)]);
                    break;
                case MongoReadCommand.Kind.Values or MongoReadCommand.Kind.Whole:
                    using (var answer = await CallAsync(limited => MongoCommands.RunRawAsync(_database, null, command.Command, limited), ct))
                    {
                        yield return new(command.Answer == MongoReadCommand.Kind.Values
                            ? ValuesOf(answer, columns, command.Field!, maxRowBytes)
                            : [() => columns.Read(answer.Slice, maxRowBytes, isAnswer: true)]);
                    }
                    break;
                case MongoReadCommand.Kind.CollectionNames:
                    var names = await CallAsync(async limited => (await MongoCursor.ReadAllAsync(_database, command.Command, _isFerretDb, limited)).Select(MongoSchemaReader.NameOf).ToList(), ct);
                    yield return new(names.Order(MongoSchemaReader.ByName).Select<string, RowReader>(name => () => columns.ReadValue(MongoReadCommand.NameColumn, name)));
                    break;
                case MongoReadCommand.Kind.CountedDocuments:
                    var count = await CallAsync(async limited =>
                    {
                        var counted = await MongoCursor.ReadAllAsync(_database, command.Command, _isFerretDb, limited);
                        return counted.Count == 0 ? 0L : counted[0]["n"].ToInt64();
                    }, ct);
                    yield return new([() => columns.ReadValue(MongoReadCommand.CountColumn, count)]);
                    break;
                default:
                    await using (var cursor = await CallAsync(limited => MongoCursor.OpenAsync(_database, command.Command, limited), ct))
                    {
                        while (true)
                        {
                            yield return new(cursor.Batch.Select<RawBsonDocument, RowReader>(document => () => columns.Read(document.Slice, maxRowBytes)), cursor.HasMore);
                            if (!cursor.HasMore)
                            {
                                break;
                            }
                            ct.ThrowIfCancellationRequested();
                            var nextMaxTimeMs = _isFerretDb ? _time.Next() : null;
                            await CallAsync(async limited =>
                            {
                                await cursor.FetchAsync(batchSize, nextMaxTimeMs, limited);
                                return true;
                            }, ct);
                        }
                    }
                    break;
            }
        }

        // Every call to the server: its time counted and limited, and its errors in this provider's words.
        private Task<T> MeasuredAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct)
            => _time.Measure(() => MongoPatience.WithinAsync(_time.Patience(), _clock, limited => MongoErrors.Run(() => call(limited)), ct));

        private async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct)
        {
            try
            {
                // Nothing is sent for a run that is stopped already: the call below doesn't get ct.
                ct.ThrowIfCancellationRequested();
                // FerretDB works on whatever happens to the call, so the call isn't ended with ct: only the waiting is (MongoLeftBehind).
                // It always has a time limit there, so Patience is never null; were it, the call would have no end of its own.
                return _isFerretDb && _time.Patience() is { } patience
                    ? await _time.Measure(() => _left.AwaitAsync(
                        MongoPatience.WithinAsync(patience, _clock, limited => MongoErrors.Run(() => call(limited)), CancellationToken.None), ct))
                    : await MeasuredAsync(call, ct);
            }
            catch (MongoDatabaseException ex) when (ex.Code == MongoErrors.MaxTimeMSExpired)
            {
                throw _time.Explain(ex);
            }
        }

        // Lazy, so that a list that isn't one is found where the rows are read.
        private static IEnumerable<RowReader> ValuesOf(RawBsonDocument answer, MongoColumns columns, string field, long maxRowBytes)
        {
            foreach (var row in columns.ReadValues(field, ((RawBsonArray)answer["values"]).Slice, maxRowBytes))
            {
                yield return row;
            }
        }

        // The driver throws all of these for bytes that make no sense to it, some of which a server stores without a word: when it goes on to
        // the next row, and when it reads one.
        private static IEnumerable<RowReader> Rows(Answer answer)
        {
            using var all = answer.Rows.GetEnumerator();
            while (Readable(all.MoveNext))
            {
                yield return all.Current;
            }
        }

        private static T Readable<T>(Func<T> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (MongoErrors.IsBroken(ex))
            {
                throw new MongoDatabaseException(Unreadable);
            }
        }
    }
}

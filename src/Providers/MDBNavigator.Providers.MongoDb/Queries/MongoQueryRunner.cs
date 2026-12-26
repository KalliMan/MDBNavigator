using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.MongoDb
{
    // Runs a script command by command and streams what they answer, as PostgresQueryRunner does. The script is read as a whole first
    // (MongoScript), so a mistake anywhere in it means that nothing of it runs.
    // Each command that returns something has one result set. Documents become rows with a column for each of their fields (MongoColumns).
    // Plans come as one document from explain(), so StreamPlan stays a feature this server type doesn't have.
    internal sealed class MongoQueryRunner : IQueryRunner
    {
        internal const string NoWriting = "Commands that change something can't be run yet. These read: find, findOne, aggregate, countDocuments, estimatedDocumentCount, "
            + "distinct, getIndexes, and db.getCollectionNames(), db.getCollectionInfos() and db.stats().";
        internal const string NoCollation = "FerretDB doesn't use a collation: it compares and sorts texts by their bytes.";
        internal const string Unreadable = "A document of the result can't be read. It holds something that this app doesn't know.";

        // The rows of one answer of the server, made while they are read. HasMore: another answer follows.
        private sealed record Answer(IEnumerable<(object?[] Row, long Bytes)> Rows, bool HasMore = false);

        // A batch is sent before it has all its rows when it is this large.
        private const int BatchTargetBytes = 1024 * 1024;

        private readonly IMongoDatabase _database;
        private readonly bool _isFerretDb;
        private readonly TimeProvider _clock;
        private readonly MongoTimeLimit _time;

        public MongoQueryRunner(IMongoDatabase database, MongoServerInfo server, TimeProvider clock)
        {
            _database = database;
            _isFerretDb = server.IsFerretDb;
            _clock = clock;
            _time = new MongoTimeLimit(server.IsFerretDb, clock);
        }

        public void LimitRun(TimeSpan timeLeft) => _time.StartRun(timeLeft);

        public async IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
            int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var read = MongoScript.Read(script);
            if ((read.Failure ?? Refusal(read.Statements)) is { } failure)
            {
                yield return failure.Statement;
                throw failure.Error;
            }

            for (var index = 0; index < read.Statements.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var statement = read.Statements[index];
                yield return new StatementStarted { StatementIndex = index, StatementCount = read.Statements.Count, Line = statement.Line, Offset = statement.Offset };

                var command = MongoReadCommand.From(statement.Command, batchSize, maxRowsPerResultSet);
                if (command.UsesCollation && _isFerretDb)
                {
                    onNotice?.Invoke(new QueryNotice(index, "WARNING", NoCollation, null, null));
                }
                _time.StartStatement(command.MaxTimeMs, commandTimeoutSeconds);
                var stopwatch = Stopwatch.StartNew();
                long rowCount = 0;
                await foreach (var batch in StreamResultAsync(command, index, batchSize, maxRowsPerResultSet, maxRowBytes ?? long.MaxValue, ct))
                {
                    rowCount += batch.Rows.Count;
                    if (stats is not null)
                    {
                        stats.RowCount += batch.Rows.Count;
                        stats.Truncated |= batch.Truncated;
                    }
                    yield return batch;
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

        // Before anything runs, as a mistake in the text. Until the step that writes (2.15d).
        private static MongoScriptFailure? Refusal(IReadOnlyList<MongoStatement> statements)
        {
            for (var index = 0; index < statements.Count; index++)
            {
                if (statements[index] is { Command.Writes: true } statement)
                {
                    return new(new StatementStarted { StatementIndex = index, StatementCount = statements.Count, Line = statement.Line, Offset = statement.Offset },
                        new MongoScriptException(NoWriting, statement.Offset));
                }
            }
            return null;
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
                foreach (var (row, size) in answer.Rows)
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
                    yield return new([columns.ReadValue(MongoReadCommand.CountColumn, estimate)]);
                    break;
                case MongoReadCommand.Kind.Values or MongoReadCommand.Kind.Whole:
                    using (var answer = await CallAsync(limited => MongoCommands.RunRawAsync(_database, null, command.Command, limited), ct))
                    {
                        yield return new(command.Answer == MongoReadCommand.Kind.Values
                            ? Read(ValuesOf(answer, columns, command.Field!, maxRowBytes))
                            : Read([answer], document => columns.Read(document.Slice, maxRowBytes, isAnswer: true)));
                    }
                    break;
                case MongoReadCommand.Kind.CollectionNames:
                    var names = await CallAsync(async limited => (await MongoCursor.ReadAllAsync(_database, command.Command, limited)).Select(MongoSchemaReader.NameOf).ToList(), ct);
                    yield return new(names.Order(MongoSchemaReader.ByName).Select(name => columns.ReadValue(MongoReadCommand.NameColumn, name)));
                    break;
                case MongoReadCommand.Kind.CountedDocuments:
                    var count = await CallAsync(async limited =>
                    {
                        var counted = await MongoCursor.ReadAllAsync(_database, command.Command, limited);
                        return counted.Count == 0 ? 0L : counted[0]["n"].ToInt64();
                    }, ct);
                    yield return new([columns.ReadValue(MongoReadCommand.CountColumn, count)]);
                    break;
                default:
                    await using (var cursor = await CallAsync(limited => MongoCursor.OpenAsync(_database, command.Command, limited), ct))
                    {
                        while (true)
                        {
                            yield return new(Read(cursor.Batch, document => columns.Read(document.Slice, maxRowBytes)), cursor.HasMore);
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
        private async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct)
        {
            try
            {
                return await _time.Measure(() => MongoPatience.WithinAsync(_time.Patience(), _clock, limited => MongoErrors.Run(() => call(limited)), ct));
            }
            catch (MongoDatabaseException ex) when (ex.Code == MongoErrors.MaxTimeMSExpired)
            {
                throw _time.Explain(ex);
            }
        }

        // Lazy, so that a list that isn't one is found where the rows are read.
        private static IEnumerable<(object?[] Row, long Bytes)> ValuesOf(RawBsonDocument answer, MongoColumns columns, string field, long maxRowBytes)
        {
            foreach (var row in columns.ReadValues(field, ((RawBsonArray)answer["values"]).Slice, maxRowBytes))
            {
                yield return row;
            }
        }

        private static IEnumerable<(object?[] Row, long Bytes)> Read(IEnumerable<RawBsonDocument> documents, Func<RawBsonDocument, (object?[] Row, long Bytes)> read)
            => Read(documents.Select(read));

        // The driver throws all of these for bytes that make no sense to it, some of which a server stores without a word.
        private static IEnumerable<(object?[] Row, long Bytes)> Read(IEnumerable<(object?[] Row, long Bytes)> rows)
        {
            using var all = rows.GetEnumerator();
            while (true)
            {
                try
                {
                    if (!all.MoveNext())
                    {
                        yield break;
                    }
                }
                catch (Exception ex) when (MongoErrors.IsBroken(ex))
                {
                    throw new MongoDatabaseException(Unreadable);
                }
                yield return all.Current;
            }
        }
    }
}

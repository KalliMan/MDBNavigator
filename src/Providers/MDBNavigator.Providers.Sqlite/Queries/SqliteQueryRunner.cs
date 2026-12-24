using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace MDBNavigator.Providers.Sqlite
{
    // Runs a script statement by statement (SqliteScriptSplitter) and streams its result sets, as PostgresQueryRunner does. The work is
    // SqliteScriptRun's, on a thread and a connection of its own (SqliteWork); this side only passes on what it sends.
    // A plan (SqliteExplain) goes the same way, without a stream: it is one value.
    // Where the users may change the files, every script gets a connection that can: only SQLite could tell which ones need it.
    internal sealed class SqliteQueryRunner : IQueryRunner
    {
        private readonly SqliteFolder _folder;
        private readonly SqliteWorkPlaces _places;
        private readonly string? _database;

        // database: null for a client without one (the connect test), which runs nothing.
        public SqliteQueryRunner(SqliteFolder folder, SqliteWorkPlaces places, string? database)
        {
            _folder = folder;
            _places = places;
            _database = database;
        }

        public async IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
            int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var database = _database ?? throw new InvalidOperationException("A SQLite query needs a database.");
            var statements = SqliteScriptSplitter.Split(script);

            // One waits here while the next is made, so a slow browser slows the query down instead of filling the memory.
            var items = Channel.CreateBounded<QueryStreamItem>(new BoundedChannelOptions(1) { SingleReader = true, SingleWriter = true });
            SqliteScriptRun? run = null;
            var work = await SqliteWork.StartAsync(_places, _folder, database, _places.Options.AllowWrites,
                work =>
                {
                    run = new SqliteScriptRun(work, items.Writer, batchSize, commandTimeoutSeconds, maxRowsPerResultSet, maxRowBytes);
                    run.Run(statements);
                },
                onWaiting: () => onNotice?.Invoke(new QueryNotice(0, "INFO",
                    $"Waiting for a free place: the limit of SQLite queries at once on this server is {_places.Options.MaxConcurrentQueries} (Sqlite:MaxConcurrentQueries).", null, null)),
                ct);
            // Also when the file couldn't be opened, and the script never began.
            _ = work.Done.ContinueWith(_ => items.Writer.TryComplete(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            // Disposed before EndAsync's end can be waited for, and after any Stop that is running.
            using var stop = ct.Register(work.Stop);
            try
            {
                // The run's token ends the wait at once.
                while (await HasMoreAsync(items.Reader, ct))
                {
                    while (!ct.IsCancellationRequested && items.Reader.TryRead(out var item))
                    {
                        Count(item, stats);
                        yield return item;
                    }
                }
                if (ct.IsCancellationRequested)
                {
                    // Waits for the thread. A statement that was over by then is reported: what it changed is saved.
                    await work.EndAsync();
                    foreach (var item in OverBeforeStop(items.Reader, run?.Unsent ?? []))
                    {
                        Count(item, stats);
                        yield return item;
                    }
                    ct.ThrowIfCancellationRequested();
                }
                // Over, so this only throws the script's error.
                await work.Done;
            }
            finally
            {
                await work.EndAsync();
            }
        }

        private static async Task<bool> HasMoreAsync(ChannelReader<QueryStreamItem> items, CancellationToken ct)
        {
            try
            {
                return await items.WaitToReadAsync(ct) && !ct.IsCancellationRequested;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        // What the thread had sent when Stop came and nobody read, up to the end of a statement. Without such an end it is of no use.
        private static List<QueryStreamItem> OverBeforeStop(ChannelReader<QueryStreamItem> items, IReadOnlyList<QueryStreamItem> unsent)
        {
            var left = new List<QueryStreamItem>();
            while (items.TryRead(out var item))
            {
                left.Add(item);
            }
            left.AddRange(unsent);
            var end = left.FindLastIndex(item => item is StatementFinished);
            foreach (var finished in left.OfType<StatementFinished>())
            {
                finished.IsAfterStop = true;
            }
            return left[..(end + 1)];
        }

        // Counted when an item is passed on, not when it is made: the thread is ahead, and the run's row limit asks after each batch.
        private static void Count(QueryStreamItem item, QueryStreamStats? stats)
        {
            if (stats is null)
            {
                return;
            }
            if (item is QueryBatch batch)
            {
                stats.RowCount += batch.Rows.Count;
                stats.Truncated |= batch.Truncated;
            }
            else if (item is StatementFinished { RecordsAffected: >= 0 } finished)
            {
                // As a long, so that many statements can't make the total negative.
                stats.RecordsAffected = (int)Math.Min((long)Math.Max(stats.RecordsAffected, 0) + finished.RecordsAffected, int.MaxValue);
            }
        }

        // Waits for a free place like a script, but without saying so: a plan run has no notices.
        public async IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var database = _database ?? throw new InvalidOperationException("A SQLite plan needs a database.");
            var statement = SqliteExplain.Check(SqliteScriptSplitter.Split(script), analyze);
            // No PrefixLength: an error's place doesn't count the prefix (SqliteWork.Prepare).
            yield return new StatementStarted { StatementIndex = 0, StatementCount = 1, Line = statement.Line, Offset = statement.Offset };

            var plan = "";
            var work = await SqliteWork.StartAsync(_places, _folder, database, false,
                work => plan = SqliteExplain.Read(work, statement, commandTimeoutSeconds, maxRowBytes), onWaiting: null, ct);
            try
            {
                // The run's token ends the wait at once. EndAsync then stops the work and waits for its thread.
                await work.Done.WaitAsync(ct);
            }
            finally
            {
                await work.EndAsync();
            }
            yield return new QueryBatch
            {
                StatementIndex = 0,
                ResultSetIndex = 0,
                IsFirstBatch = true,
                IsLastBatch = true,
                BatchIndex = 0,
                Columns = [new ColumnInfo("QUERY PLAN", DbTypeCategory.Json, "sqlite-json")],
                Rows = [[plan]]
            };
        }
    }
}

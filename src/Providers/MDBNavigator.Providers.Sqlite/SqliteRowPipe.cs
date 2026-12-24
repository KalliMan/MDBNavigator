using MDBNavigator.Providers.Abstractions;
using System.Diagnostics;
using System.Threading.Channels;

namespace MDBNavigator.Providers.Sqlite
{
    // Hands rows that arrive asynchronously (an upload, another database) to the thread of a SqliteWork, which only knows blocking calls. A few
    // batches wait in between, so a slow file slows the sender down instead of filling the memory.
    internal sealed class SqliteRowPipe
    {
        private const int BatchRows = 500;
        // A row can have a million characters, and one more row than this can be in a batch.
        private const int BatchCharacters = 256 * 1024;
        private const int BatchesAhead = 4;

        // How often the waiting thread looks whether it has to stop.
        private const int MsBetweenLooks = 100;

        private readonly Channel<List<string?[]>> _batches = Channel.CreateBounded<List<string?[]>>(new BoundedChannelOptions(BatchesAhead) { SingleReader = true, SingleWriter = true });

        // Reads the rows until their end, until the work is over, or until ct is cancelled. Never throws: what the rows throw comes out of Read, after
        // the rows before it. When it is over, nobody reads from the rows any more.
        internal async Task FillAsync(IAsyncEnumerable<string?[]> rows, Task workDone, CancellationToken ct)
        {
            // Nobody takes any more then, and a write that waits ends.
            _ = workDone.ContinueWith(_ => _batches.Writer.TryComplete(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var batch = new List<string?[]>();
            var characters = 0L;
            Exception? error = null;
            try
            {
                await foreach (var row in rows.WithCancellation(ct))
                {
                    if (workDone.IsCompleted)
                    {
                        return;
                    }
                    batch.Add(row);
                    characters += row.Sum(text => (long)(text?.Length ?? 0));
                    if (batch.Count == BatchRows || characters >= BatchCharacters)
                    {
                        await _batches.Writer.WriteAsync(batch, ct);
                        batch = [];
                        characters = 0;
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            try
            {
                // The rows before an error too: what is wrong with one of them comes first in the file.
                if (batch.Count > 0)
                {
                    await _batches.Writer.WriteAsync(batch, ct);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
            {
                error ??= ex;
            }
            _batches.Writer.TryComplete(error);
        }

        // On the work's thread. patience: how long all the waiting together may take, because the file is locked meanwhile; null: no limit.
        // tooSlow: the message when it is over.
        internal IEnumerable<string?[]> Read(SqliteWork work, TimeSpan? patience, string tooSlow)
        {
            var waited = new Stopwatch();
            while (true)
            {
                while (_batches.Reader.TryRead(out var batch))
                {
                    foreach (var row in batch)
                    {
                        yield return row;
                    }
                }
                waited.Start();
                var more = _batches.Reader.WaitToReadAsync().AsTask();
                while (Task.WaitAny([more], MsBetweenLooks) < 0)
                {
                    work.ThrowIfMustStop();
                    if (waited.Elapsed > patience)
                    {
                        throw new InvalidScriptException(tooSlow);
                    }
                }
                waited.Stop();
                // Throws what the rows threw.
                if (!more.GetAwaiter().GetResult())
                {
                    yield break;
                }
            }
        }
    }
}

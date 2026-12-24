using MDBNavigator.Providers.Abstractions;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace MDBNavigator.Providers.Sqlite
{
    // Hands rows that arrive asynchronously (an upload, another database) to the thread of a SqliteWork, which only knows blocking calls: FillAsync
    // and Read. Or the rows of a file from that thread to somebody who awaits them: Fill and ReadAllAsync. A few batches wait in between, so who is
    // slower slows the other down instead of filling the memory.
    internal sealed class SqliteRowPipe
    {
        private const int BatchRows = 500;
        // A row can have 32 million characters. One with more than this goes alone.
        private const int BatchCharacters = 256 * 1024;
        private const int BatchesAhead = 4;
        // In all batches that are on their way or being worked on. A batch that has more by itself goes when there is no other.
        internal const int MaxCharacters = BatchesAhead * BatchCharacters;

        // How often the waiting thread looks whether it has to stop.
        private const int MsBetweenLooks = 100;

        private sealed class Batch
        {
            internal List<string?[]> Rows { get; } = [];
            internal long Characters { get; private set; }
            internal bool IsFull => Rows.Count == BatchRows || Characters >= BatchCharacters;

            // Whether a row of so many characters should wait for the next batch.
            internal bool IsTooFullFor(long characters) => Rows.Count > 0 && characters >= BatchCharacters;

            internal void Add(string?[] row, long characters)
            {
                Rows.Add(row);
                Characters += characters;
            }
        }

        private readonly Channel<Batch> _batches = Channel.CreateBounded<Batch>(new BoundedChannelOptions(BatchesAhead) { SingleReader = true, SingleWriter = true });

        private readonly Lock _lock = new();
        // Those of the batches that were sent and not worked off yet.
        private long _characters;
        // Set while the sender waits for room.
        private TaskCompletionSource? _room;

        internal long Characters { get { lock (_lock) { return _characters; } } }

        // Reads the rows until their end, until the work is over, or until ct is cancelled. Never throws: what the rows throw comes out of Read, after
        // the rows before it. When it is over, nobody reads from the rows any more.
        internal async Task FillAsync(IAsyncEnumerable<string?[]> rows, Task workDone, CancellationToken ct)
        {
            // Nobody takes any more then, and a write that waits ends.
            _ = workDone.ContinueWith(_ => _batches.Writer.TryComplete(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var batch = new Batch();
            Exception? error = null;
            try
            {
                await foreach (var row in rows.WithCancellation(ct))
                {
                    if (workDone.IsCompleted)
                    {
                        return;
                    }
                    var characters = CharactersOf(row);
                    if (batch.IsTooFullFor(characters))
                    {
                        await SendAsync(batch, workDone, ct);
                        batch = new Batch();
                    }
                    batch.Add(row, characters);
                    if (batch.IsFull)
                    {
                        await SendAsync(batch, workDone, ct);
                        batch = new Batch();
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
                if (batch.Rows.Count > 0)
                {
                    await SendAsync(batch, workDone, ct);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
            {
                error ??= ex;
            }
            _batches.Writer.TryComplete(error);
        }

        private async Task SendAsync(Batch batch, Task workDone, CancellationToken ct)
        {
            while (RoomFor(batch) is { } room)
            {
                await Task.WhenAny(room, workDone).WaitAsync(ct);
                if (workDone.IsCompleted)
                {
                    throw new ChannelClosedException();
                }
            }
            await _batches.Writer.WriteAsync(batch, ct);
        }

        // Null when there is room, which is taken then. Otherwise ends when there may be.
        private Task? RoomFor(Batch batch)
        {
            lock (_lock)
            {
                if (_characters == 0 || _characters + batch.Characters <= MaxCharacters)
                {
                    _characters += batch.Characters;
                    return null;
                }
                _room ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return _room.Task;
            }
        }

        // The receiver is through with the batch.
        private void Release(Batch batch)
        {
            // The receiver may keep the batch until it gets the next one.
            batch.Rows.Clear();
            TaskCompletionSource? room;
            lock (_lock)
            {
                _characters -= batch.Characters;
                (room, _room) = (_room, null);
            }
            room?.SetResult();
        }

        // On the work's thread: waits until there is a row, an error or the end, without a limit but Stop. For before the file is locked.
        internal void WaitForFirst(SqliteWork work) => Wait(work, _batches.Reader.WaitToReadAsync().AsTask());

        // On the work's thread. patience: how long all the waiting together may take, because the file is locked meanwhile; null: no limit.
        // tooSlow: the message when it is over. eachWait: the limit is one for each time that the thread has to wait.
        internal IEnumerable<string?[]> Read(SqliteWork work, TimeSpan? patience, string tooSlow, bool eachWait = false)
        {
            var waited = new Stopwatch();
            while (true)
            {
                while (_batches.Reader.TryRead(out var batch))
                {
                    foreach (var row in batch.Rows)
                    {
                        yield return row;
                    }
                    Release(batch);
                }
                if (eachWait)
                {
                    waited.Reset();
                }
                waited.Start();
                var more = _batches.Reader.WaitToReadAsync().AsTask();
                Wait(work, more, () =>
                {
                    if (waited.Elapsed > patience)
                    {
                        throw new InvalidScriptException(tooSlow);
                    }
                });
                waited.Stop();
                // Throws what the rows threw.
                if (!more.GetAwaiter().GetResult())
                {
                    yield break;
                }
            }
        }

        internal static void Wait(SqliteWork work, Task task, Action? look = null)
        {
            while (Task.WaitAny([task], MsBetweenLooks) < 0)
            {
                work.ThrowIfMustStop();
                look?.Invoke();
            }
        }

        // ---- From the thread to somebody who awaits ----

        // On the work's thread, until the end of the rows. Never throws: what the rows throw comes out of ReadAllAsync, after the rows before it.
        internal void Fill(SqliteWork work, IEnumerable<string?[]> rows)
        {
            var batch = new Batch();
            Exception? error = null;
            try
            {
                foreach (var row in rows)
                {
                    var characters = CharactersOf(row);
                    if (batch.IsTooFullFor(characters))
                    {
                        Send(work, batch);
                        batch = new Batch();
                    }
                    batch.Add(row, characters);
                    if (batch.IsFull)
                    {
                        Send(work, batch);
                        batch = new Batch();
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            try
            {
                Send(work, batch);
            }
            catch (Exception ex)
            {
                error ??= ex;
            }
            End(error);
        }

        // Ends the rows, with an error or without one. The first end counts.
        internal void End(Exception? error) => _batches.Writer.TryComplete(error);

        private void Send(SqliteWork work, Batch batch)
        {
            while (RoomFor(batch) is { } room)
            {
                Wait(work, room);
            }
            while (!_batches.Writer.TryWrite(batch))
            {
                Wait(work, _batches.Writer.WaitToWriteAsync().AsTask());
            }
        }

        internal async IAsyncEnumerable<string?[]> ReadAllAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var batch in _batches.Reader.ReadAllAsync(ct))
            {
                foreach (var row in batch.Rows)
                {
                    yield return row;
                }
                Release(batch);
            }
        }

        // What a row counts, here and for the limit of a row between database types.
        internal static long CharactersOf(string?[] row) => row.Sum(text => (long)(text?.Length ?? 0));
    }
}

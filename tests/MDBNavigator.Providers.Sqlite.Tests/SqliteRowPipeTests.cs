using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // How many rows wait between two sides of which one is slow.
    public sealed class SqliteRowPipeTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();
        private readonly SqliteWorkPlaces _places = new(new SqliteOptions());

        public SqliteRowPipeTests() => _files.Create("a.db", "create table t(a);");

        public void Dispose() => _files.Dispose();

        // Rows of so many characters, and how many of them were asked for.
        private static async IAsyncEnumerable<string?[]> Rows(int count, int characters, StrongBox<int> asked)
        {
            for (var i = 0; i < count; i++)
            {
                asked.Value++;
                yield return [new string('x', characters)];
                await Task.Yield();
            }
        }

        private static IEnumerable<string?[]> RowsNow(int count, int characters, StrongBox<int> asked)
        {
            for (var i = 0; i < count; i++)
            {
                asked.Value++;
                yield return [new string('x', characters)];
            }
        }

        // One row is worked on, and one waits for room. Of short ones 4 batches wait, one is worked on, one is full.
        [Theory]
        [InlineData(20, 3_000_000, 2)]
        [InlineData(20, 600_000, 2)]
        [InlineData(20, 300_000, 4)]
        [InlineData(5000, 1, 3000)]
        public async Task Little_waits_for_a_slow_receiver(int count, int characters, int most)
        {
            foreach (var toTheThread in new[] { true, false })
            {
                var pipe = new SqliteRowPipe();
                var asked = new StrongBox<int>();
                var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var goOn = new ManualResetEventSlim();
                var received = 0;
                void Take()
                {
                    if (++received == 1)
                    {
                        first.SetResult();
                        goOn.Wait();
                    }
                }
                Task all;
                if (toTheThread)
                {
                    var work = await SqliteWork.StartAsync(_places, _files.Open(), "a.db", false, work =>
                    {
                        foreach (var _ in pipe.Read(work, null, ""))
                        {
                            Take();
                        }
                    }, null, default);
                    all = Task.WhenAll(work.Done, pipe.FillAsync(Rows(count, characters, asked), work.Done, default));
                }
                else
                {
                    var work = await SqliteWork.StartAsync(_places, _files.Open(), "a.db", false, work => pipe.Fill(work, RowsNow(count, characters, asked)), null, default);
                    all = Task.WhenAll(work.Done, Task.Run(async () =>
                    {
                        await foreach (var _ in pipe.ReadAllAsync(default))
                        {
                            Take();
                        }
                    }));
                }
                await first.Task;
                await Task.Delay(300);
                Assert.InRange(asked.Value, 1, most);
                Assert.InRange(pipe.Characters, 1, Math.Max(SqliteRowPipe.MaxCharacters, characters));
                goOn.Set();
                await all.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal((count, count, 0L), (received, asked.Value, pipe.Characters));
            }
        }

        // The work ends, or Stop comes, while the sender waits for room.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_sender_without_a_receiver_ends(bool byStop)
        {
            var pipe = new SqliteRowPipe();
            using var stop = new CancellationTokenSource();
            var over = new TaskCompletionSource();
            var asked = new StrongBox<int>();
            var sending = pipe.FillAsync(Rows(100, 1_000_000, asked), over.Task, stop.Token);
            await Task.Delay(300);
            Assert.False(sending.IsCompleted);
            if (byStop)
            {
                stop.Cancel();
            }
            else
            {
                over.SetResult();
            }
            await sending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.InRange(asked.Value, 1, 3);
        }
    }
}

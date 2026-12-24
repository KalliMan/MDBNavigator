namespace MDBNavigator.Providers.Sqlite.Tests
{
    // A disk that stops answering, as a network path does: SQLite's thread asks how much space is left while it writes, and gets no answer.
    // Nobody waits longer than half a second for such a thread. There is one place, so whoever gets it knows that the thread is over.
    internal sealed class HangingDisk : IDisposable
    {
        private readonly ManualResetEventSlim _answers = new(true);

        internal HangingDisk() => Places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true, MaxConcurrentQueries = 1 })
        {
            MinFreeDiskBytes = _ => 0, GiveUpAfter = TimeSpan.FromMilliseconds(500),
            FreeDiskBytes = _ =>
            {
                _answers.Wait();
                return long.MaxValue;
            }
        };

        internal SqliteWorkPlaces Places { get; }
        internal CancellationTokenSource Stop { get; } = new();

        // Stop comes when SQLite has surely asked.
        internal void Hang()
        {
            if (_answers.IsSet)
            {
                _answers.Reset();
                Stop.CancelAfter(1000);
            }
        }

        internal async Task AnswerAsync(SqliteFolder folder, string database)
        {
            Assert.True(await Task.WhenAny(SqliteWork.RunAsync(Places, folder, database, write: false, _ => 0, TimeSpan.FromMilliseconds(200), default)) is { IsFaulted: true });
            _answers.Set();
            await SqliteWork.RunAsync(Places, folder, database, write: false, _ => 0, TimeSpan.FromSeconds(30), default);
        }

        public void Dispose()
        {
            _answers.Set();
            Stop.Dispose();
        }
    }
}

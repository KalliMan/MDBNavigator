using Microsoft.Data.SqlClient;

namespace MDBNavigator.Providers.SqlServer
{
    // Stop and the run limits: cancels a command that runs with SqlClient's synchronous calls, which don't know the token
    // (SqlServerQueryRunner says why they are used). For scripts and for the source of a copy to another database type.
    // Again and again, because a cancel that comes before SqlClient has sent the command does nothing, and the command would
    // then run without an end. On a task, so that whoever cancels the token (a Stop request) never waits for SqlClient.
    internal sealed class SqlServerStopOnCancel : IAsyncDisposable
    {
        private static readonly TimeSpan Again = TimeSpan.FromMilliseconds(100);

        private readonly SqlCommand _command;
        private readonly CancellationTokenSource _commandOver = new();
        private readonly CancellationTokenRegistration _registration;
        private Task _cancelling = Task.CompletedTask;

        public SqlServerStopOnCancel(SqlCommand command, CancellationToken ct)
        {
            _command = command;
            _registration = ct.Register(() => _cancelling = Task.Run(CancelUntilOverAsync));
        }

        private async Task CancelUntilOverAsync()
        {
            while (!_commandOver.IsCancellationRequested)
            {
                try
                {
                    _command.Cancel();
                }
                catch (Exception)
                {
                    // The command is over or the connection is gone.
                }
                await Task.Delay(Again, _commandOver.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        // Returns when no cancel can come any more: what runs next on the connection (a rollback) must not get one.
        public async ValueTask DisposeAsync()
        {
            await _registration.DisposeAsync();
            await _commandOver.CancelAsync();
            await _cancelling;
            _commandOver.Dispose();
        }
    }
}

using MDBNavigator.Workbench.Infrastructure.QueryRuns;

namespace MDBNavigator.API.Tests
{
    // A run that is over while its server still works on it keeps its user's place. No container.
    public class CommandExecutionRegistryTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

        private readonly CommandExecutionRegistry _registry = new();

        // A run that is over, with what its server still does.
        private void Run(string executionId, Task? serverWork)
        {
            var cancellation = _registry.TryRegister("user:tab", "1", executionId, maxPerUser: 1);
            Assert.NotNull(cancellation);
            _registry.Complete("user:tab", executionId, cancellation, serverWork);
        }

        private CancellationTokenSource? Register(string sessionId, string executionId, int maxPerUser = 1)
            => _registry.TryRegister(sessionId, "1", executionId, maxPerUser);

        // The place is freed by a continuation of the server's work, which can come a moment after the work has ended.
        private async Task UntilNoneEndingAsync()
        {
            using var limit = new CancellationTokenSource(Wait);
            while (_registry.EndingRuns("user:tab") > 0)
            {
                await Task.Delay(10, limit.Token);
            }
        }

        [Fact]
        public void A_run_whose_server_works_on_keeps_its_users_place()
        {
            var work = new TaskCompletionSource();

            Run("run", work.Task);

            Assert.Null(Register("user:tab", "next"));
            Assert.Null(Register("user:other-tab", "next"));
            Assert.Equal(1, _registry.EndingRuns("user:other-tab"));
            Assert.Equal(0, _registry.EndingRuns("another:tab"));
            Assert.NotNull(Register("another:tab", "next"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task The_place_is_free_when_the_servers_work_has_ended(bool fails)
        {
            var work = new TaskCompletionSource();
            Run("run", work.Task);

            if (fails)
            {
                work.SetException(new InvalidOperationException("Gone."));
            }
            else
            {
                work.SetResult();
            }
            await UntilNoneEndingAsync();

            Assert.NotNull(Register("user:tab", "next"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Without_work_that_goes_on_the_place_is_free_at_once(bool hasWork)
        {
            Run("run", hasWork ? Task.CompletedTask : null);

            Assert.Equal(0, _registry.EndingRuns("user:tab"));
            Assert.NotNull(Register("user:tab", "next"));
        }

        [Fact]
        public void A_new_run_with_the_same_id_does_not_get_past_the_count()
        {
            Run("run", new TaskCompletionSource().Task);

            Assert.Null(Register("user:tab", "run"));
        }

        [Fact]
        public void Without_a_limit_there_is_always_a_place()
        {
            Run("run", new TaskCompletionSource().Task);

            Assert.NotNull(Register("user:tab", "next", maxPerUser: 0));
        }
    }
}

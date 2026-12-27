namespace MDBNavigator.Providers.MongoDb.Tests
{
    public class MongoLeftBehindTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

        private sealed class Result : IDisposable
        {
            public bool IsDisposed { get; private set; }
            public void Dispose() => IsDisposed = true;
        }

        private sealed class AsyncResult : IAsyncDisposable
        {
            public bool IsDisposed { get; private set; }

            public ValueTask DisposeAsync()
            {
                IsDisposed = true;
                return ValueTask.CompletedTask;
            }
        }

        private readonly MongoLeftBehind _left = new();
        private readonly CancellationTokenSource _stop = new();

        // A call that is left behind: stopped while it hasn't ended.
        private async Task<TaskCompletionSource<T>> LeaveAsync<T>()
        {
            var call = new TaskCompletionSource<T>();
            var waiting = _left.AwaitAsync(call.Task, _stop.Token);
            await _stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            return call;
        }

        [Fact]
        public async Task A_call_that_ends_first_gives_its_result_and_leaves_nothing()
        {
            var result = new Result();

            var given = await _left.AwaitAsync(Task.FromResult(result), _stop.Token);

            Assert.Same(result, given);
            Assert.False(result.IsDisposed);
            Assert.True(_left.All.IsCompleted);
        }

        [Fact]
        public async Task A_stopped_call_goes_on_and_its_result_is_disposed()
        {
            var call = await LeaveAsync<Result>();
            Assert.False(_left.All.IsCompleted);
            var result = new Result();

            call.SetResult(result);
            await _left.All.WaitAsync(Wait);

            Assert.True(result.IsDisposed);
        }

        [Fact]
        public async Task A_stopped_calls_result_that_needs_time_to_close_is_disposed_too()
        {
            var call = await LeaveAsync<AsyncResult>();
            Assert.False(_left.All.IsCompleted);
            var result = new AsyncResult();

            call.SetResult(result);
            await _left.All.WaitAsync(Wait);

            Assert.True(result.IsDisposed);
        }

        [Fact]
        public async Task A_call_that_fails_after_the_stop_ends_all_the_same()
        {
            var call = await LeaveAsync<Result>();

            call.SetException(new InvalidOperationException("Gone."));
            await _left.All.WaitAsync(Wait);

            Assert.True(_left.All.IsCompletedSuccessfully);
        }

        [Fact]
        public async Task All_ends_only_after_every_call_that_was_left_behind()
        {
            var first = await LeaveAsync<int>();
            var second = new TaskCompletionSource<int>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _left.AwaitAsync(second.Task, _stop.Token));

            first.SetResult(1);
            Assert.False(_left.All.IsCompleted);
            second.SetResult(2);
            await _left.All.WaitAsync(Wait);

            Assert.True(_left.All.IsCompletedSuccessfully);
        }
    }
}

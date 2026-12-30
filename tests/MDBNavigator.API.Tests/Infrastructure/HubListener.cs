using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using System.Collections.Concurrent;
using System.Text.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // A connected SignalR hub for one tab. It files every message under its execution id, so a test can ask for the
    // messages of the run it started.
    public sealed class HubListener : IAsyncDisposable
    {
        private readonly HubConnection _connection;
        private readonly ConcurrentDictionary<string, ExecutionMessages> _executions = new();
        private readonly ConcurrentDictionary<string, CopyMessages> _copies = new();

        private HubListener(HubConnection connection)
        {
            _connection = connection;
            _connection.On<JsonElement>("StatementStarted", message =>
            {
                var execution = Seen(message, "StatementStarted");
                execution.Statements.Enqueue(message);
                execution.FirstStatementStarted.TrySetResult(message);
            });
            _connection.On<JsonElement>("BatchCommandResult", message => Seen(message, "BatchCommandResult").Batches.Enqueue(message));
            _connection.On<JsonElement>("StatementFinished", message => Seen(message, "StatementFinished").StatementResults.Enqueue(message));
            _connection.On<JsonElement>("Notice", message => Seen(message, "Notice").Notices.Enqueue(message));
            _connection.On<JsonElement>("CommandFinished", message => Seen(message, "CommandFinished").Finished.TrySetResult(message));
            _connection.On<JsonElement>("TableCopyProgress", message => CopySeen(message, "TableCopyProgress").Progress.Enqueue(message));
            _connection.On<JsonElement>("TableCopyFinished", message => CopySeen(message, "TableCopyFinished").Finished.TrySetResult(message));
            _connection.On<JsonElement>("TableCopyBatchProgress", message => CopySeen(message, "TableCopyBatchProgress").BatchProgress.Enqueue(message));
            _connection.On<JsonElement>("TableCopyBatchTableFinished", message => CopySeen(message, "TableCopyBatchTableFinished").BatchTables.Enqueue(message));
            _connection.On<JsonElement>("TableCopyBatchFinished", message => CopySeen(message, "TableCopyBatchFinished").BatchFinished.TrySetResult(message));
        }

        // Long polling through the test server's own handler, or with webSocket the one connection that a browser keeps open.
        // Long polling asks for each message with a new request, which is refused once the session is over: a test whose run
        // ends the session needs webSocket, or the run's last message is lost when it is sent a moment after that.
        public static async Task<HubListener> StartAsync(ApiFactory factory, string tabId, string cookie, bool webSocket = false)
        {
            var connection = new HubConnectionBuilder()
                .WithUrl($"https://localhost/batchCommandResult?tabId={tabId}", options =>
                {
                    options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                    options.Transports = webSocket ? HttpTransportType.WebSockets : HttpTransportType.LongPolling;
                    options.Headers.Add("Cookie", cookie);
                    if (webSocket)
                    {
                        options.WebSocketFactory = async (context, ct) =>
                        {
                            var client = factory.Server.CreateWebSocketClient();
                            client.ConfigureRequest = request => request.Headers.Cookie = cookie;
                            return await client.ConnectAsync(context.Uri, ct);
                        };
                    }
                })
                .Build();

            var listener = new HubListener(connection);
            await connection.StartAsync();
            await WaitUntilJoinedAsync(connection);
            return listener;
        }

        // StartAsync returns before the hub's OnConnectedAsync has run (SignalR answers the handshake first), and only there
        // does the connection join its tab's group, which gets the results. A run started at once could finish before that,
        // and its messages were lost: on a slow machine now and then a test waited for them in vain. SignalR handles a
        // connection's calls only after its OnConnectedAsync, so the answer to any call proves that the group is joined. The
        // hub has no methods to call, so the answer is an error.
        private static async Task WaitUntilJoinedAsync(HubConnection connection)
        {
            try
            {
                await connection.InvokeAsync("NoSuchMethod");
            }
            catch (HubException)
            {
            }
        }

        public Task<JsonElement> WaitForStatementStartedAsync(string executionId, TimeSpan timeout)
            => WaitAsync(MessagesOf(executionId).FirstStatementStarted, executionId, "StatementStarted", timeout);

        public Task<JsonElement> WaitForFinishedAsync(string executionId, TimeSpan timeout)
            => WaitAsync(MessagesOf(executionId).Finished, executionId, "CommandFinished", timeout);

        public IReadOnlyList<JsonElement> Statements(string executionId) => MessagesOf(executionId).Statements.ToArray();

        public IReadOnlyList<JsonElement> Batches(string executionId) => MessagesOf(executionId).Batches.ToArray();

        public IReadOnlyList<JsonElement> StatementResults(string executionId) => MessagesOf(executionId).StatementResults.ToArray();

        public IReadOnlyList<JsonElement> Notices(string executionId) => MessagesOf(executionId).Notices.ToArray();

        // The hub's messages of one run by name, in the order they arrived.
        public IReadOnlyList<string> Arrival(string executionId) => MessagesOf(executionId).Arrival.ToArray();

        public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

        private ExecutionMessages MessagesOf(string executionId) => _executions.GetOrAdd(executionId, _ => new ExecutionMessages());

        private ExecutionMessages Seen(JsonElement message, string name)
        {
            var execution = MessagesOf(message);
            execution.Arrival.Enqueue(name);
            return execution;
        }

        private ExecutionMessages MessagesOf(JsonElement message) => MessagesOf(message.GetProperty("executionId").GetString()!);

        private static async Task<JsonElement> WaitAsync(TaskCompletionSource<JsonElement> source, string executionId, string eventName, TimeSpan timeout)
        {
            var done = await Task.WhenAny(source.Task, Task.Delay(timeout));
            if (done != source.Task)
            {
                throw new TimeoutException($"No {eventName} message for execution {executionId} within {timeout.TotalSeconds:0} seconds.");
            }

            return await source.Task;
        }

        // ---- Table copies (messages are filed under "copyId") ----

        public Task<JsonElement> WaitForCopyFinishedAsync(string copyId, TimeSpan timeout)
            => WaitAsync(CopyMessagesOf(copyId).Finished, copyId, "TableCopyFinished", timeout);

        public IReadOnlyList<JsonElement> CopyProgress(string copyId) => CopyMessagesOf(copyId).Progress.ToArray();

        // The hub's messages of one copy by name, in the order they arrived.
        public IReadOnlyList<string> CopyArrival(string copyId) => CopyMessagesOf(copyId).Arrival.ToArray();

        public Task<JsonElement> WaitForCopyBatchFinishedAsync(string copyId, TimeSpan timeout)
            => WaitAsync(CopyMessagesOf(copyId).BatchFinished, copyId, "TableCopyBatchFinished", timeout);

        public IReadOnlyList<JsonElement> CopyBatchTables(string copyId) => CopyMessagesOf(copyId).BatchTables.ToArray();

        public IReadOnlyList<JsonElement> CopyBatchProgress(string copyId) => CopyMessagesOf(copyId).BatchProgress.ToArray();

        // The first TableCopyProgress that matches, or null when none arrives within the timeout.
        public Task<JsonElement?> WaitForCopyProgressAsync(string copyId, Func<JsonElement, bool> match, TimeSpan timeout)
            => WaitForAsync(CopyMessagesOf(copyId).Progress, match, timeout);

        // The same for the TableCopyBatchProgress of a batch.
        public Task<JsonElement?> WaitForCopyBatchProgressAsync(string copyId, Func<JsonElement, bool> match, TimeSpan timeout)
            => WaitForAsync(CopyMessagesOf(copyId).BatchProgress, match, timeout);

        private static async Task<JsonElement?> WaitForAsync(ConcurrentQueue<JsonElement> messages, Func<JsonElement, bool> match, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                foreach (var progress in messages)
                {
                    if (match(progress))
                    {
                        return progress;
                    }
                }

                await Task.Delay(50);
            }

            return null;
        }

        private CopyMessages CopyMessagesOf(string copyId) => _copies.GetOrAdd(copyId, _ => new CopyMessages());

        private CopyMessages CopySeen(JsonElement message, string name)
        {
            var copy = CopyMessagesOf(message.GetProperty("copyId").GetString()!);
            copy.Arrival.Enqueue(name);
            return copy;
        }

        private sealed class CopyMessages
        {
            public ConcurrentQueue<JsonElement> Progress { get; } = new();
            public ConcurrentQueue<JsonElement> BatchProgress { get; } = new();
            public ConcurrentQueue<JsonElement> BatchTables { get; } = new();
            public ConcurrentQueue<string> Arrival { get; } = new();
            public TaskCompletionSource<JsonElement> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<JsonElement> BatchFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // Messages arrive on another thread, so everything here is thread-safe, and the completion sources run their
        // continuations elsewhere to keep the hub's receive loop free.
        private sealed class ExecutionMessages
        {
            public ConcurrentQueue<JsonElement> Statements { get; } = new();
            public ConcurrentQueue<JsonElement> Batches { get; } = new();
            public ConcurrentQueue<JsonElement> StatementResults { get; } = new();
            public ConcurrentQueue<JsonElement> Notices { get; } = new();
            public ConcurrentQueue<string> Arrival { get; } = new();
            public TaskCompletionSource<JsonElement> FirstStatementStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<JsonElement> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}

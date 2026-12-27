using MDBNavigator.SharedKernel;
using MDBNavigator.Workbench.Application.Queries;
using System.Collections.Concurrent;

namespace MDBNavigator.Workbench.Infrastructure.QueryRuns
{
    public class CommandExecutionRegistry : ICommandExecutionRegistry
    {
        private sealed record Execution(string SessionId, IReadOnlyCollection<string> ConnectionIds, CancellationTokenSource Cts);

        private readonly ConcurrentDictionary<string, Execution> _executions = new();
        // Runs that are over while their server works on: FerretDB can't be stopped. Each keeps a place of its user's until then. Not kept
        // under the run's id: a new run with the same id would take its place and the count would be one short.
        private readonly ConcurrentDictionary<object, string> _ending = new();
        // Makes counting a user's runs and adding one a single step, so two requests at once can't both get the
        // last free place. Only registering takes it; removing a run can only lower the count.
        private readonly Lock _registerLock = new();

        private static string GetKey(string sessionId, string executionId) => $"{sessionId}_{executionId}";

        public CancellationTokenSource? TryRegister(string sessionId, string connectionId, string executionId, int maxPerUser)
            => TryRegister(sessionId, [connectionId], executionId, maxPerUser);

        public CancellationTokenSource? TryRegister(string sessionId, IReadOnlyCollection<string> connectionIds, string executionId, int maxPerUser)
        {
            var key = GetKey(sessionId, executionId);
            var prefix = SessionKey.UserPrefix(SessionKey.UserIdOf(sessionId));

            lock (_registerLock)
            {
                // A run registered again under the same id replaces the old one, so the old one doesn't count.
                if (maxPerUser > 0
                    && _executions.Count(e => e.Key != key && e.Value.SessionId.StartsWith(prefix, StringComparison.Ordinal)) + EndingOf(prefix) >= maxPerUser)
                {
                    return null;
                }

                var execution = new Execution(sessionId, connectionIds, new CancellationTokenSource());
                _executions.AddOrUpdate(key, execution, (_, previous) =>
                {
                    TryCancel(previous.Cts);
                    return execution;
                });

                return execution.Cts;
            }
        }

        public void Cancel(string sessionId, string executionId)
        {
            if (_executions.TryGetValue(GetKey(sessionId, executionId), out var execution))
            {
                TryCancel(execution.Cts);
            }
        }

        public void CancelAllForConnection(string sessionId, string connectionId)
        {
            foreach (var execution in _executions.Values)
            {
                if (execution.SessionId == sessionId && execution.ConnectionIds.Contains(connectionId))
                {
                    TryCancel(execution.Cts);
                }
            }
        }

        public int CancelAllForUser(string userId)
        {
            var prefix = SessionKey.UserPrefix(userId);
            var cancelled = 0;
            foreach (var execution in _executions.Values)
            {
                if (execution.SessionId.StartsWith(prefix, StringComparison.Ordinal))
                {
                    TryCancel(execution.Cts);
                    cancelled++;
                }
            }
            return cancelled;
        }

        public void Complete(string sessionId, string executionId, CancellationTokenSource cts, Task? serverWork = null)
        {
            // Before the run is taken out of _executions: between the two the user would have a free place.
            if (serverWork is { IsCompleted: false })
            {
                var place = new object();
                _ending[place] = sessionId;
                // The provider's task ends by itself, at the latest at the time limit that went with the command.
                _ = serverWork.ContinueWith(task =>
                {
                    _ = task.Exception;
                    _ending.TryRemove(place, out _);
                }, TaskScheduler.Default);
            }

            var key = GetKey(sessionId, executionId);
            if (_executions.TryGetValue(key, out var execution) && execution.Cts == cts)
            {
                _executions.TryRemove(new KeyValuePair<string, Execution>(key, execution));
            }
            cts.Dispose();
        }

        public int EndingRuns(string sessionId) => EndingOf(SessionKey.UserPrefix(SessionKey.UserIdOf(sessionId)));

        private int EndingOf(string prefix) => _ending.Values.Count(session => session.StartsWith(prefix, StringComparison.Ordinal));

        private static void TryCancel(CancellationTokenSource cts)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The execution finished between lookup and cancel.
            }
        }
    }
}

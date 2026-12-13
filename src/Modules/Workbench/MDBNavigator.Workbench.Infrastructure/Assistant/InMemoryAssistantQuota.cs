using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.Workbench.Infrastructure.Assistant
{
    // The daily allowances (Assistant settings), counted in memory per UTC day: a restart starts the counts again, and
    // the AI services' own limits are the backstop. The server-wide allowance is meant to stay below what the free
    // services give together, so users see this message and not a provider's error.
    public sealed class InMemoryAssistantQuota : IAssistantQuota
    {
        private readonly TimeProvider _time;
        private readonly AssistantOptions _options;
        private readonly object _lock = new();
        private readonly Dictionary<string, int> _perUser = [];
        private DateOnly _day;
        private int _server;

        public InMemoryAssistantQuota(TimeProvider time, AssistantOptions options)
        {
            _time = time;
            _options = options;
            _day = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        }

        public void Take(string userId, bool isGuest)
        {
            lock (_lock)
            {
                var now = _time.GetUtcNow().UtcDateTime;
                StartNewDayIfNeeded(now);
                var untilMidnight = now.Date.AddDays(1) - now;

                if (_options.RequestsPerDay > 0 && _server >= _options.RequestsPerDay)
                {
                    throw new TooManyRequestsException(
                        "The AI assistant has reached today's limit on this server. It is available again after midnight UTC.", untilMidnight);
                }

                var userLimit = isGuest ? _options.GuestRequestsPerDay : _options.RequestsPerUserPerDay;
                _perUser.TryGetValue(userId, out var used);
                if (userLimit > 0 && used >= userLimit)
                {
                    throw new TooManyRequestsException(
                        $"You have used today's {userLimit} AI requests. They are available again after midnight UTC.", untilMidnight);
                }

                _server++;
                _perUser[userId] = used + 1;
            }
        }

        public void GiveBack(string userId)
        {
            lock (_lock)
            {
                // After midnight the counts were (or will be) cleared; what is left belongs to the new day.
                if (_day != DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime))
                {
                    return;
                }

                // A user with nothing counted today took no request today (the day rolled over since), so there is nothing to return.
                if (_perUser.TryGetValue(userId, out var used) && used > 0)
                {
                    _perUser[userId] = used - 1;
                    _server = Math.Max(0, _server - 1);
                }
            }
        }

        private void StartNewDayIfNeeded(DateTime now)
        {
            var today = DateOnly.FromDateTime(now);
            if (today != _day)
            {
                _day = today;
                _server = 0;
                _perUser.Clear();
            }
        }
    }
}

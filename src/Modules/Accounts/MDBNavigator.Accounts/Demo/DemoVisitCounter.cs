using MDBNavigator.Accounts.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;

namespace MDBNavigator.Accounts.Demo
{
    // Counts the demo's visits per day (UTC). Counting happens in memory and is written once a minute, so anonymous
    // requests never write to the database.
    //
    // To count a browser once a day, its address and user agent are hashed with a random key and the hash is kept in
    // memory until the day ends. Key and hashes are never stored, so nothing leads back to a visitor. After a restart
    // the key is new: someone who comes back the same day is counted again.
    public sealed class DemoVisitCounter
    {
        // Bounds the memory (a few MB). Above it, the day's further visitors are no longer counted, only page opens.
        private const int MaxVisitorsPerDay = 50_000;

        // Programs that say what they are. Others are counted: this is an estimate, not a bot filter.
        private static readonly string[] BotWords = ["bot", "crawl", "spider", "preview", "headless"];

        private readonly IServiceScopeFactory _scopes;
        private readonly TimeProvider _time;

        private readonly Lock _sync = new();
        private readonly Dictionary<DateOnly, DemoDailyCount> _pending = [];
        private readonly HashSet<Guid> _seenToday = [];
        private DateOnly _seenDay;
        private byte[] _key = [];

        // The background loop and the admin's page may write at the same time.
        private readonly SemaphoreSlim _writing = new(1, 1);

        public DemoVisitCounter(IServiceScopeFactory scopes, TimeProvider time)
        {
            _scopes = scopes;
            _time = time;
        }

        public void PageOpened(string address, string userAgent)
        {
            if (userAgent.Length == 0 || BotWords.Any(word => userAgent.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            lock (_sync)
            {
                var today = Today();
                if (_seenDay != today || _key.Length == 0)
                {
                    _seenDay = today;
                    _key = RandomNumberGenerator.GetBytes(32);
                    _seenToday.Clear();
                }

                var counts = PendingFor(today);
                counts.PageOpens++;
                var hash = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{address}\n{userAgent}"));
                // Half the hash is plenty to tell a day's visitors apart.
                if (_seenToday.Count < MaxVisitorsPerDay && _seenToday.Add(new Guid(hash.AsSpan(0, 16))))
                {
                    counts.Visitors++;
                }
            }
        }

        public void LinkSent()
        {
            lock (_sync)
            {
                PendingFor(Today()).LinksSent++;
            }
        }

        public void DemoStarted()
        {
            lock (_sync)
            {
                PendingFor(Today()).DemoStarts++;
            }
        }

        // The last days, newest first, today included; a day without visits is there with zeros.
        public async Task<IReadOnlyList<DemoDailyCount>> GetLastDaysAsync(int days, CancellationToken ct)
        {
            await WriteAsync();

            var today = Today();
            var first = today.AddDays(1 - days);
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AccountsDbContext>();
            var stored = await db.DemoDailyCounts.AsNoTracking().Where(c => c.Day >= first).ToDictionaryAsync(c => c.Day, ct);
            return [.. Enumerable.Range(0, days).Select(back => today.AddDays(-back))
                .Select(day => stored.GetValueOrDefault(day) ?? new DemoDailyCount { Day = day })];
        }

        // Adds what was counted since the last write. If writing fails, the counts stay for the next try. Can't be
        // cancelled: a write cut off halfway could be counted twice.
        public async Task WriteAsync()
        {
            await _writing.WaitAsync();
            try
            {
                List<DemoDailyCount> taken;
                lock (_sync)
                {
                    taken = [.. _pending.Values];
                    _pending.Clear();
                }

                for (var i = 0; i < taken.Count; i++)
                {
                    try
                    {
                        await AddToDatabaseAsync(taken[i]);
                    }
                    catch
                    {
                        PutBack(taken.Skip(i));
                        throw;
                    }
                }
            }
            finally
            {
                _writing.Release();
            }
        }

        private async Task AddToDatabaseAsync(DemoDailyCount c)
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AccountsDbContext>();
            // One statement that adds, so it doesn't matter whether the day's row exists. The values are parameters.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO demo_daily_counts (day, page_opens, visitors, links_sent, demo_starts)
                VALUES ({c.Day}, {c.PageOpens}, {c.Visitors}, {c.LinksSent}, {c.DemoStarts})
                ON CONFLICT (day) DO UPDATE SET
                    page_opens = page_opens + excluded.page_opens,
                    visitors = visitors + excluded.visitors,
                    links_sent = links_sent + excluded.links_sent,
                    demo_starts = demo_starts + excluded.demo_starts
                """);
        }

        private void PutBack(IEnumerable<DemoDailyCount> counts)
        {
            lock (_sync)
            {
                foreach (var c in counts)
                {
                    var pending = PendingFor(c.Day);
                    pending.PageOpens += c.PageOpens;
                    pending.Visitors += c.Visitors;
                    pending.LinksSent += c.LinksSent;
                    pending.DemoStarts += c.DemoStarts;
                }
            }
        }

        // Only inside the lock.
        private DemoDailyCount PendingFor(DateOnly day)
        {
            if (!_pending.TryGetValue(day, out var counts))
            {
                _pending[day] = counts = new DemoDailyCount { Day = day };
            }
            return counts;
        }

        private DateOnly Today() => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
    }

    // Writes the counts once a minute, and once more when the app stops.
    internal sealed class DemoVisitCounterService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

        private readonly DemoVisitCounter _counter;
        private readonly TimeProvider _time;
        private readonly ILogger<DemoVisitCounterService> _logger;

        public DemoVisitCounterService(DemoVisitCounter counter, TimeProvider time, ILogger<DemoVisitCounterService> logger)
        {
            _counter = counter;
            _time = time;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(Interval, _time);
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    await WriteAsync();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Shutting down.
            }
            await WriteAsync();
        }

        private async Task WriteAsync()
        {
            try
            {
                await _counter.WriteAsync();
            }
            catch (Exception ex)
            {
                // Tried again in a minute; the counts are still there.
                _logger.LogError(ex, "Writing the demo's visit counts failed");
            }
        }
    }
}

using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Application.Assistant;
using MDBNavigator.Workbench.Infrastructure.Assistant;

namespace MDBNavigator.API.Tests
{
    // The assistant's daily allowances: pure, with a clock the test moves.
    public class AssistantQuotaTests
    {
        private static (InMemoryAssistantQuota Quota, TestClock Clock) Create(int perDay = 100, int perUser = 30, int perGuest = 10)
        {
            var clock = new TestClock();
            return (new InMemoryAssistantQuota(clock, new AssistantOptions
            {
                RequestsPerDay = perDay,
                RequestsPerUserPerDay = perUser,
                GuestRequestsPerDay = perGuest
            }), clock);
        }

        // Moves the clock to just after the next 00:00 UTC.
        private static void PassMidnight(TestClock clock)
        {
            var now = clock.GetUtcNow();
            clock.Advance(now.UtcDateTime.Date.AddDays(1) - now.UtcDateTime + TimeSpan.FromMinutes(1));
        }

        [Fact]
        public void A_user_gets_the_per_user_allowance_and_then_a_refusal_that_says_so()
        {
            var (quota, _) = Create(perUser: 3);

            for (var i = 0; i < 3; i++)
            {
                quota.Take("alice", isGuest: false);
            }
            var refused = Assert.Throws<TooManyRequestsException>(() => quota.Take("alice", isGuest: false));

            Assert.Equal("You have used today's 3 AI requests. They are available again after midnight UTC.", refused.Message);
            // Another user is not affected.
            quota.Take("bob", isGuest: false);
        }

        [Fact]
        public void A_guest_has_the_guest_allowance()
        {
            var (quota, _) = Create(perUser: 30, perGuest: 2);

            quota.Take("guest", isGuest: true);
            quota.Take("guest", isGuest: true);

            var refused = Assert.Throws<TooManyRequestsException>(() => quota.Take("guest", isGuest: true));
            Assert.Contains("2 AI requests", refused.Message);
        }

        [Fact]
        public void The_server_limit_is_checked_first_and_counts_everyone()
        {
            var (quota, _) = Create(perDay: 2, perUser: 1);

            quota.Take("alice", isGuest: false);
            quota.Take("bob", isGuest: false);

            // Alice has used her own allowance too, but the server's message wins.
            var refused = Assert.Throws<TooManyRequestsException>(() => quota.Take("alice", isGuest: false));
            Assert.Equal("The AI assistant has reached today's limit on this server. It is available again after midnight UTC.", refused.Message);
        }

        [Fact]
        public void Zero_means_no_limit()
        {
            var (quota, _) = Create(perDay: 0, perUser: 0, perGuest: 0);

            for (var i = 0; i < 500; i++)
            {
                quota.Take("alice", isGuest: false);
                quota.Take("guest", isGuest: true);
            }
        }

        [Fact]
        public void A_refused_request_is_not_counted()
        {
            var (quota, _) = Create(perDay: 100, perUser: 1);
            quota.Take("alice", isGuest: false);

            Assert.Throws<TooManyRequestsException>(() => quota.Take("alice", isGuest: false));
            Assert.Throws<TooManyRequestsException>(() => quota.Take("alice", isGuest: false));
            quota.GiveBack("alice");

            // The one real request was given back; the refused ones counted nothing, so one more fits and no more.
            quota.Take("alice", isGuest: false);
            Assert.Throws<TooManyRequestsException>(() => quota.Take("alice", isGuest: false));
        }

        [Fact]
        public void The_next_day_starts_the_counts_again()
        {
            var (quota, clock) = Create(perDay: 1, perUser: 1);
            quota.Take("alice", isGuest: false);
            Assert.Throws<TooManyRequestsException>(() => quota.Take("alice", isGuest: false));

            PassMidnight(clock);

            quota.Take("alice", isGuest: false);
        }

        [Fact]
        public void Give_back_returns_one_from_both_counts_and_never_goes_below_zero()
        {
            var (quota, _) = Create(perDay: 1, perUser: 1);

            quota.GiveBack("alice");
            quota.GiveBack("alice");
            quota.Take("alice", isGuest: false);
            Assert.Throws<TooManyRequestsException>(() => quota.Take("bob", isGuest: false));

            quota.GiveBack("alice");

            // The server's count is free again, and so is Alice's.
            quota.Take("bob", isGuest: false);
            quota.GiveBack("bob");
            quota.Take("alice", isGuest: false);
        }

        [Fact]
        public void Give_back_after_midnight_takes_nothing_from_the_new_day()
        {
            var (quota, clock) = Create(perDay: 1, perUser: 5);
            quota.Take("alice", isGuest: false);
            PassMidnight(clock);
            quota.Take("bob", isGuest: false);

            // Alice's request was yesterday's: it must not free anything today (the server's one request is Bob's).
            quota.GiveBack("alice");
            Assert.Throws<TooManyRequestsException>(() => quota.Take("carol", isGuest: false));
        }

        [Fact]
        public void The_refusal_says_how_long_until_midnight_UTC()
        {
            var (quota, clock) = Create(perUser: 1);
            quota.Take("alice", isGuest: false);

            var refused = Assert.Throws<TooManyRequestsException>(() => quota.Take("alice", isGuest: false));

            var now = clock.GetUtcNow().UtcDateTime;
            var untilMidnight = now.Date.AddDays(1) - now;
            Assert.NotNull(refused.RetryAfter);
            // The clock runs on between the refusal and this check, so the answer is a little longer than what is left now.
            Assert.InRange(refused.RetryAfter!.Value, untilMidnight, untilMidnight + TimeSpan.FromSeconds(5));
        }
    }
}

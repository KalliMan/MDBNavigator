namespace MDBNavigator.Providers.MongoDb.Tests
{
    public class MongoTimeLimitTests
    {
        private sealed class Clock : TimeProvider
        {
            private long _now;
            public override long TimestampFrequency => TimeSpan.TicksPerSecond;
            public override long GetTimestamp() => _now;
            public void Pass(double seconds) => _now += TimeSpan.FromSeconds(seconds).Ticks;
        }

        private readonly Clock _clock = new();

        private MongoTimeLimit Limit(bool isFerretDb = false) => new(isFerretDb, _clock);

        private Task Call(MongoTimeLimit limit, double seconds) => limit.Measure(() =>
        {
            _clock.Pass(seconds);
            return Task.FromResult(true);
        });

        [Theory]
        [InlineData(null)]
        [InlineData(0)]
        public void Without_any_limit_MongoDB_gets_none_and_FerretDB_its_ten_minutes(int? commandTimeout)
        {
            var (mongo, ferret) = (Limit(), Limit(isFerretDb: true));
            mongo.StartStatement(null, commandTimeout);
            ferret.StartStatement(null, commandTimeout);

            Assert.Null(mongo.Next());
            Assert.Equal(600_000, ferret.Next());
        }

        // Half a minute more than the server may take, for the way of its answer.
        [Theory]
        [InlineData(null, 0, null, null)]
        [InlineData(500, 0, null, 30.5)]
        [InlineData(null, 20, null, 50.0)]
        [InlineData(60_000, 20, null, 50.0)]
        // The run's limit has one second more, as for the server.
        [InlineData(null, 0, 5.0, 36.0)]
        public void The_app_waits_a_little_longer_than_the_server_may_take(int? own, int commandTimeout, double? runLeft, double? expected)
        {
            var limit = Limit();
            if (runLeft is { } left)
            {
                limit.StartRun(TimeSpan.FromSeconds(left));
            }
            limit.StartStatement(own, commandTimeout);

            Assert.Equal(expected, limit.Patience()?.TotalSeconds);
        }

        [Fact]
        public async Task The_app_never_waits_less_than_that()
        {
            var limit = Limit();
            limit.StartStatement(null, 20);
            await Call(limit, 12);
            Assert.Equal(38, limit.Patience()?.TotalSeconds);
            await Call(limit, 100);
            Assert.Equal(30, limit.Patience()?.TotalSeconds);
        }

        // Asking for it must not change what an error is explained with: MongoDB gets no new time with a getMore.
        [Fact]
        public async Task Waiting_does_not_change_what_ran_out()
        {
            var limit = Limit();
            limit.StartRun(TimeSpan.FromSeconds(100));
            limit.StartStatement(null, 30);
            Assert.Equal(30_000, limit.Next());
            await Call(limit, 5);
            _clock.Pass(90);

            Assert.Equal(36, limit.Patience()?.TotalSeconds);
            Assert.StartsWith("Stopped after 30 seconds", limit.Explain(new MongoDatabaseException("x", 50)).Message);
        }

        [Theory]
        [InlineData(500, 30, 500)]
        [InlineData(60_000, 30, 30_000)]
        [InlineData(null, 30, 30_000)]
        [InlineData(int.MaxValue, 0, int.MaxValue)]
        public void The_smaller_one_counts(int? own, int commandTimeout, int expected)
        {
            // FerretDB's own limit is only for a command that has no other.
            foreach (var limit in new[] { Limit(), Limit(isFerretDb: true) })
            {
                limit.StartStatement(own, commandTimeout);
                Assert.Equal(expected, limit.Next());
            }
        }

        [Fact]
        public async Task Only_the_time_in_the_server_counts_and_each_statement_begins_anew()
        {
            var limit = Limit(isFerretDb: true);
            limit.StartStatement(null, 30);
            await Call(limit, 10);
            // The browser takes its time.
            _clock.Pass(100);

            Assert.Equal(20_000, limit.Next());

            limit.StartStatement(null, 30);
            Assert.Equal(30_000, limit.Next());
        }

        [Fact]
        public void The_run_ends_for_the_server_a_second_after_the_app()
        {
            var limit = Limit();
            limit.StartRun(TimeSpan.FromSeconds(60));
            _clock.Pass(20);
            limit.StartStatement(null, null);

            Assert.Equal(41_000, limit.Next());
        }

        [Fact]
        public async Task A_time_that_is_over_is_never_0_which_means_no_limit()
        {
            var limit = Limit();
            limit.StartStatement(100, null);
            await Call(limit, 5);

            Assert.Equal(1, limit.Next());
        }

        [Theory]
        [InlineData(1_500, 0, 0, "Stopped after 1,500 ms, the maxTimeMS of this command.", 0)]
        [InlineData(null, 30, 0, "Stopped after 30 seconds, this server's time limit for one command.", 50)]
        [InlineData(null, 0, 0, "Stopped after 10 minutes. FerretDB can't be stopped otherwise, so there is always a limit; maxTimeMS sets another one.", 50)]
        [InlineData(null, 0, 60, "the server's own", 50)]
        public void The_message_names_the_limit_that_ended_it(int? own, int commandTimeout, int run, string message, int code)
        {
            var limit = Limit(isFerretDb: true);
            if (run > 0)
            {
                limit.StartRun(TimeSpan.FromSeconds(run));
            }
            limit.StartStatement(own, commandTimeout);
            limit.Next();

            var error = limit.Explain(new MongoDatabaseException("the server's own", 50, "MaxTimeMSExpired"));

            Assert.Equal((message, code), (error.Message, error.Code));
        }
    }
}

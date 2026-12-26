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

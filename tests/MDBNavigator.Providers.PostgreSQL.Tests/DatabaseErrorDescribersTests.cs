using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Npgsql;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    // The describer the app resolves: it asks each provider's own, by the exception's type.
    public class DatabaseErrorDescribersTests
    {
        // Recognises TimeoutException and answers with fixed values, so a test can tell whose answer it got.
        private sealed class FakeDescriber : IProviderErrorDescriber
        {
            private readonly string _prefix;

            public FakeDescriber(string prefix = "fake: ") => _prefix = prefix;

            public bool Recognises(Exception exception) => exception is TimeoutException;
            public string Describe(Exception exception) => _prefix + exception.Message;
            public DatabaseErrorKind Classify(Exception exception) => DatabaseErrorKind.LimitReached;
            public int? OffsetInScript(Exception exception, string script, StatementStarted statement) => 7;
            public bool IsCancellation(Exception exception) => true;
        }

        private static StatementStarted Statement() =>
            new() { StatementIndex = 0, StatementCount = 1, Line = 1, Offset = 0 };

        private static DatabaseErrorDescribers Postgres() => new([new PostgresErrorDescriber()]);

        [Fact]
        public void A_postgres_error_is_described_by_the_postgres_describer()
        {
            var describers = new DatabaseErrorDescribers([new PostgresErrorDescriber(), new FakeDescriber()]);
            var ex = new PostgresException("relation \"x\" does not exist", "ERROR", "ERROR", "42P01", hint: "h", position: 15);

            Assert.Equal(new PostgresErrorDescriber().Describe(ex), describers.Describe(ex));
            Assert.Equal(DatabaseErrorKind.Other, describers.Classify(ex));
            Assert.Equal(14, describers.OffsetInScript(ex, "select * from x", Statement()));
        }

        [Fact]
        public void The_next_describer_answers_what_the_first_does_not_recognise()
        {
            var describers = new DatabaseErrorDescribers([new PostgresErrorDescriber(), new FakeDescriber()]);
            var ex = new TimeoutException("slow");

            Assert.Equal("fake: slow", describers.Describe(ex));
            Assert.Equal(DatabaseErrorKind.LimitReached, describers.Classify(ex));
            Assert.Equal(7, describers.OffsetInScript(ex, "select 1", Statement()));
            Assert.True(describers.IsCancellation(ex));
        }

        [Fact]
        public void The_first_describer_that_recognises_wins()
        {
            var describers = new DatabaseErrorDescribers([new FakeDescriber(), new FakeDescriber("second: ")]);

            Assert.Equal("fake: slow", describers.Describe(new TimeoutException("slow")));
        }

        [Fact]
        public void An_exception_no_provider_recognises_keeps_its_message()
        {
            var describers = new DatabaseErrorDescribers([new PostgresErrorDescriber(), new FakeDescriber()]);
            var ex = new InvalidOperationException("not a database error");

            Assert.Equal("not a database error", describers.Describe(ex));
            Assert.Equal(DatabaseErrorKind.Other, describers.Classify(ex));
            Assert.Null(describers.OffsetInScript(ex, "select 1", Statement()));
            Assert.False(describers.IsCancellation(ex));
        }

        [Fact]
        public void An_operation_cancelled_is_a_cancellation()
        {
            foreach (var describers in new[] { new DatabaseErrorDescribers([]), Postgres() })
            {
                Assert.True(describers.IsCancellation(new OperationCanceledException()));
                Assert.True(describers.IsCancellation(new TaskCanceledException()));
            }
        }

        [Theory]
        [InlineData("57014", true)] // query canceled (a statement_timeout gives it too)
        [InlineData("42601", false)] // syntax error
        [InlineData("25006", false)] // write in a read-only transaction
        public void Postgres_57014_is_a_cancellation_and_other_states_are_not(string sqlState, bool expected)
        {
            var ex = new PostgresException("message", "ERROR", "ERROR", sqlState);

            Assert.Equal(expected, Postgres().IsCancellation(ex));
        }

        [Fact]
        public void The_postgres_describer_recognises_npgsql_exceptions_only()
        {
            var describer = new PostgresErrorDescriber();

            Assert.True(describer.Recognises(new NpgsqlException("x")));
            Assert.True(describer.Recognises(new PostgresException("message", "ERROR", "ERROR", "42601")));
            Assert.False(describer.Recognises(new InvalidOperationException()));
            Assert.False(describer.Recognises(new TimeoutException()));
        }
    }
}

using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // SQL Server's errors in SSMS's words, and the cancel. (SqlException can't be built outside SqlClient, so the lines and
    // the cancel numbers are checked through the pure overloads.)
    public class SqlServerErrorDescriberTests
    {
        private static readonly SqlServerErrorDescriber Describer = new();

        [Fact]
        public void Each_error_is_a_line_in_the_SSMS_style()
        {
            var text = SqlServerErrorDescriber.Describe([
                (4060, 11, 1, "Cannot open database \"x\" requested by the login. The login failed."),
                (18456, 14, 1, "Login failed for user 'u'."),
            ]);

            Assert.Equal(
                "Msg 4060, Level 11, State 1: Cannot open database \"x\" requested by the login. The login failed.\n"
                + "Msg 18456, Level 14, State 1: Login failed for user 'u'.",
                text);
        }

        [Fact]
        public void One_error_is_one_line()
        {
            Assert.Equal(
                "Msg 208, Level 16, State 1: Invalid object name 'x'.",
                SqlServerErrorDescriber.Describe([(208, 16, 1, "Invalid object name 'x'.")]));
        }

        [Fact]
        public void Only_SqlClient_errors_are_recognised()
        {
            Assert.False(Describer.Recognises(new InvalidOperationException("x")));
            Assert.False(Describer.Recognises(new OperationCanceledException()));
        }

        [Fact]
        public void The_errors_of_a_batch_are_recognised_and_described_in_their_order()
        {
            var exception = new SqlServerBatchException([
                new SqlServerBatchError(2627, 14, 1, 1, "", "Violation of PRIMARY KEY constraint 'PK_t'."),
                new SqlServerBatchError(208, 16, 1, 3, "", "Invalid object name 'no_such'."),
            ]);

            Assert.True(Describer.Recognises(exception));
            Assert.False(Describer.IsCancellation(exception));
            Assert.Equal(
                "Msg 2627, Level 14, State 1: Violation of PRIMARY KEY constraint 'PK_t'.\n"
                + "Msg 208, Level 16, State 1: Invalid object name 'no_such'.",
                Describer.Describe(exception));
            Assert.Equal(Describer.Describe(exception), exception.Message);
        }

        [Fact]
        public void Another_exception_keeps_its_message()
        {
            Assert.Equal("Not a database error.", Describer.Describe(new InvalidOperationException("Not a database error.")));
        }

        [Fact]
        public void A_cancelled_command_is_a_cancellation()
        {
            Assert.True(Describer.IsCancellation(new OperationCanceledException()));
            Assert.True(Describer.IsCancellation(new TaskCanceledException()));
            Assert.False(Describer.IsCancellation(new InvalidOperationException()));
        }

        [Fact]
        public void SqlClients_cancel_error_is_a_cancellation()
        {
            Assert.True(SqlServerErrorDescriber.IsCancellation([(0, 11, 0)]));
            Assert.False(SqlServerErrorDescriber.IsCancellation([(208, 16, 1)]));
            Assert.False(SqlServerErrorDescriber.IsCancellation([(0, 20, 0)]));
            Assert.False(SqlServerErrorDescriber.IsCancellation([]));
            Assert.True(SqlServerErrorDescriber.IsCancellation([(3621, 10, 0), (0, 11, 0)]));
        }

        [Fact]
        public void Classification_and_place_come_with_running_scripts()
        {
            Assert.Equal(DatabaseErrorKind.Other, Describer.Classify(new InvalidOperationException()));
            Assert.Null(Describer.OffsetInScript(
                new InvalidOperationException(), "select 1",
                new StatementStarted { StatementIndex = 0, StatementCount = 1, Line = 1, Offset = 0 }));
        }
    }
}

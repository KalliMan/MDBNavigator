namespace MDBNavigator.Providers.SqlServer.Tests
{
    // A batch's errors: kept in order up to a limit, the rest counted in one line, and an error SqlClient threw last.
    public class SqlServerBatchErrorsTests
    {
        private static SqlServerBatchError Error(int number, byte level = 16) => new(number, level, 1, 1, "", $"Error {number}.");

        [Fact]
        public void A_batch_without_errors_has_none()
        {
            Assert.False(new SqlServerBatchErrors().Any);
        }

        [Fact]
        public void Errors_are_kept_in_their_order()
        {
            var errors = new SqlServerBatchErrors();
            errors.Add(Error(1));
            errors.Add(Error(2));

            Assert.Equal("Msg 1, Level 16, State 1: Error 1.\nMsg 2, Level 16, State 1: Error 2.", errors.ToException().Message);
        }

        [Fact]
        public void Errors_beyond_the_limit_are_counted_in_one_line()
        {
            var errors = new SqlServerBatchErrors();
            for (var i = 1; i <= SqlServerBatchErrors.MaxErrors + 5; i++)
            {
                errors.Add(Error(i));
            }

            var exception = errors.ToException();
            var lines = exception.Message.Split('\n');
            Assert.Equal(SqlServerBatchErrors.MaxErrors + 1, lines.Length);
            Assert.Equal("Msg 100, Level 16, State 1: Error 100.", lines[^2]);
            Assert.Equal("5 more errors were not shown.", lines[^1]);
            Assert.Equal(SqlServerBatchErrors.MaxErrors, exception.Errors.Count);
            Assert.Equal(5, exception.NotShown);
        }

        [Fact]
        public void A_large_count_is_written_with_a_thousands_separator()
        {
            var errors = new SqlServerBatchErrors();
            for (var i = 1; i <= SqlServerBatchErrors.MaxErrors + 1234; i++)
            {
                errors.Add(Error(i));
            }

            Assert.EndsWith("\n1,234 more errors were not shown.", errors.ToException().Message);
        }

        [Fact]
        public void An_error_SqlClient_threw_comes_last_and_is_always_kept()
        {
            var errors = new SqlServerBatchErrors();
            for (var i = 1; i <= SqlServerBatchErrors.MaxErrors + 2; i++)
            {
                errors.Add(Error(i));
            }

            var exception = errors.ToException([Error(50000, 17)]);

            var lines = exception.Message.Split('\n');
            Assert.Equal("2 more errors were not shown.", lines[^2]);
            Assert.Equal("Msg 50000, Level 17, State 1: Error 50000.", lines[^1]);
            Assert.Equal(50000, exception.Errors[^1].Number);
        }

        [Fact]
        public void A_thrown_error_alone_is_the_message()
        {
            Assert.Equal("Msg 50000, Level 17, State 1: Error 50000.", new SqlServerBatchErrors().ToException([Error(50000, 17)]).Message);
        }

        [Fact]
        public void A_follow_up_goes_under_the_error_before_it()
        {
            var errors = new SqlServerBatchErrors();
            errors.Add(Error(2627));
            Assert.True(errors.TryAddFollowUp("The statement has been terminated."));
            errors.Add(Error(208));

            Assert.Equal(
                "Msg 2627, Level 16, State 1: Error 2627.\nThe statement has been terminated.\nMsg 208, Level 16, State 1: Error 208.",
                errors.ToException().Message);
        }

        // Not seen on SQL Server 2022 (it sends the line only after an error), but then the caller shows it as a notice.
        [Fact]
        public void A_follow_up_without_an_error_is_refused()
        {
            var errors = new SqlServerBatchErrors();

            Assert.False(errors.TryAddFollowUp("The statement has been terminated."));
            Assert.False(errors.Any);
        }

        [Fact]
        public void The_follow_up_of_an_error_beyond_the_limit_is_left_out_with_it()
        {
            var errors = new SqlServerBatchErrors();
            for (var i = 1; i <= SqlServerBatchErrors.MaxErrors + 1; i++)
            {
                errors.Add(Error(i));
            }

            Assert.True(errors.TryAddFollowUp("The statement has been terminated."));
            var lines = errors.ToException().Message.Split('\n');
            Assert.Equal("Msg 100, Level 16, State 1: Error 100.", lines[^2]);
            Assert.Equal("1 more errors were not shown.", lines[^1]);
        }

        [Fact]
        public void The_exception_knows_its_batch()
        {
            var batch = SqlServerScriptSplitter.Split("select 1")[0];

            Assert.Same(batch, new SqlServerBatchErrors(batch).ToException([Error(50000, 17)]).Batch);
            Assert.Null(new SqlServerBatchErrors().ToException([Error(50000, 17)]).Batch);
        }
    }
}

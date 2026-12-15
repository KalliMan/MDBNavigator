using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // SQL Server's errors in SSMS's words, their kind for the demo's count, their place in the script, and the cancel.
    // (SqlException can't be built outside SqlClient, so they are checked through the pure overloads and
    // SqlServerBatchException.)
    public class SqlServerErrorDescriberTests
    {
        private static readonly SqlServerErrorDescriber Describer = new();

        private static SqlServerBatchError Error(int number, string message, byte level = 16, int line = 1, string procedure = "", string? followUp = null)
            => new(number, level, 1, line, procedure, message, followUp);

        private static StatementStarted Started(int index = 0, int offset = 0)
            => new() { StatementIndex = index, StatementCount = index + 1, Line = 1, Offset = offset };

        [Fact]
        public void Each_error_is_a_line_in_the_SSMS_style()
        {
            var text = SqlServerErrorDescriber.Describe([
                Error(4060, "Cannot open database \"x\" requested by the login. The login failed.", level: 11),
                Error(18456, "Login failed for user 'u'.", level: 14),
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
                SqlServerErrorDescriber.Describe([Error(208, "Invalid object name 'x'.")]));
        }

        // As SSMS's "Procedure dbo.add_order, Line 12"; in place of PostgreSQL's QUERY and CONTEXT lines.
        [Fact]
        public void An_error_inside_a_module_is_followed_by_its_name_and_line()
        {
            Assert.Equal(
                "Msg 8134, Level 16, State 1: Divide by zero error encountered.\nProcedure: dbo.add_order, line 12",
                SqlServerErrorDescriber.Describe([Error(8134, "Divide by zero error encountered.", line: 12, procedure: "dbo.add_order")]));
        }

        // A missing parameter names the procedure, at line 0 (checked).
        [Fact]
        public void A_module_error_without_a_line_names_only_the_module()
        {
            Assert.Equal(
                "Msg 201, Level 16, State 1: Procedure or function 'f' expects parameter '@a', which was not supplied.\nProcedure: dbo.f",
                SqlServerErrorDescriber.Describe([Error(201, "Procedure or function 'f' expects parameter '@a', which was not supplied.", line: 0, procedure: "dbo.f")]));
        }

        [Fact]
        public void A_follow_up_comes_after_its_error_and_its_procedure_line()
        {
            Assert.Equal(
                "Msg 547, Level 16, State 1: The INSERT statement conflicted with the FOREIGN KEY constraint \"FK_o\".\n"
                + "Procedure: dbo.add_order, line 3\n"
                + "The statement has been terminated.",
                SqlServerErrorDescriber.Describe([Error(547, "The INSERT statement conflicted with the FOREIGN KEY constraint \"FK_o\".",
                    line: 3, procedure: "dbo.add_order", followUp: "The statement has been terminated.")]));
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

        // A command outside the runner gets SQL Server's messages in the exception's errors: they are routed as the runner
        // does (see DescribeCommandErrors).
        [Fact]
        public void A_commands_terminated_line_goes_under_its_error()
        {
            Assert.Equal(
                "Msg 2627, Level 14, State 1: Violation of PRIMARY KEY constraint 'PK_t'.\nThe statement has been terminated.",
                SqlServerErrorDescriber.DescribeCommandErrors([
                    Error(2627, "Violation of PRIMARY KEY constraint 'PK_t'.", level: 14),
                    Error(3621, "The statement has been terminated.", level: 0),
                ]));
        }

        [Fact]
        public void A_commands_other_messages_are_dropped()
        {
            Assert.Equal(
                "Msg 207, Level 16, State 1: Invalid column name 'x'.",
                SqlServerErrorDescriber.DescribeCommandErrors([
                    Error(0, "hello", level: 0),
                    Error(207, "Invalid column name 'x'."),
                ]));
        }

        [Fact]
        public void A_command_with_only_messages_is_described_as_they_are()
        {
            Assert.Equal(
                "Msg 3621, Level 0, State 1: The statement has been terminated.",
                SqlServerErrorDescriber.DescribeCommandErrors([Error(3621, "The statement has been terminated.", level: 0)]));
        }

        [Fact]
        public void Another_exception_has_no_kind_and_no_place()
        {
            Assert.Equal(DatabaseErrorKind.Other, Describer.Classify(new InvalidOperationException()));
            Assert.Null(Describer.OffsetInScript(new InvalidOperationException(), "select 1", Started()));
        }

        // One case per number, each checked on SQL Server 2022 (spec: "a unit test per number").
        [Theory]
        [InlineData(229)]
        [InlineData(230)]
        [InlineData(262)]
        [InlineData(297)]
        [InlineData(300)]
        [InlineData(916)]
        [InlineData(2571)]
        [InlineData(3505)]
        [InlineData(3906)]
        [InlineData(4834)]
        [InlineData(5812)]
        [InlineData(6102)]
        [InlineData(8189)]
        [InlineData(15247)]
        [InlineData(27219)]
        public void Errors_that_only_mean_not_allowed_are_PermissionDenied(int number)
        {
            Assert.Equal(DatabaseErrorKind.PermissionDenied, SqlServerErrorDescriber.Classify([number]));
        }

        [Theory]
        [InlineData(-2)]
        [InlineData(701)]
        [InlineData(1101)]
        [InlineData(1105)]
        [InlineData(1204)]
        [InlineData(1222)]
        [InlineData(1827)]
        [InlineData(8645)]
        [InlineData(8649)]
        [InlineData(8651)]
        [InlineData(9002)]
        public void Errors_of_a_limit_are_LimitReached(int number)
        {
            Assert.Equal(DatabaseErrorKind.LimitReached, SqlServerErrorDescriber.Classify([number]));
        }

        // Mistakes, a deadlock, and the errors SQL Server words as "does not exist or you do not have permission" (1088,
        // 3701, 5011, 15151, 15406, 15517), which hide on purpose whether the object is there.
        [Theory]
        [InlineData(0)]
        [InlineData(102)]
        [InlineData(156)]
        [InlineData(207)]
        [InlineData(208)]
        [InlineData(547)]
        [InlineData(911)]
        [InlineData(1088)]
        [InlineData(1205)]
        [InlineData(2627)]
        [InlineData(3701)]
        [InlineData(5011)]
        [InlineData(8134)]
        [InlineData(15151)]
        [InlineData(15406)]
        [InlineData(15517)]
        [InlineData(50000)]
        public void Other_errors_are_mistakes(int number)
        {
            Assert.Equal(DatabaseErrorKind.Other, SqlServerErrorDescriber.Classify([number]));
        }

        [Fact]
        public void The_first_listed_error_decides()
        {
            Assert.Equal(DatabaseErrorKind.PermissionDenied, SqlServerErrorDescriber.Classify([8134, 229, 1222]));
            Assert.Equal(DatabaseErrorKind.LimitReached, SqlServerErrorDescriber.Classify([1222, 229]));
            Assert.Equal(DatabaseErrorKind.Other, SqlServerErrorDescriber.Classify([]));
        }

        [Fact]
        public void A_batch_is_classified_by_its_errors()
        {
            var exception = new SqlServerBatchException([
                Error(8134, "Divide by zero error encountered."),
                Error(229, "The INSERT permission was denied on the object 't', database 'd', schema 'dbo'.", level: 14),
            ]);

            Assert.Equal(DatabaseErrorKind.PermissionDenied, Describer.Classify(exception));
        }

        [Fact]
        public void No_number_is_both_a_refusal_and_a_limit()
        {
            Assert.Empty(SqlServerErrorDescriber.PermissionDeniedNumbers.Intersect(SqlServerErrorDescriber.LimitReachedNumbers));
        }

        [Fact]
        public void The_place_is_the_first_character_on_the_errors_line()
        {
            const string script = "select 1\nGO\n-- second\n  select nosuch from t";
            var batch = SqlServerScriptSplitter.Split(script)[1];
            var exception = new SqlServerBatchException([Error(207, "Invalid column name 'nosuch'.", line: 2)], batch: batch);

            Assert.Equal(script.IndexOf("select nosuch", StringComparison.Ordinal), Describer.OffsetInScript(exception, script, Started(1, batch.Offset)));
        }

        // The editor marks one place, and its hover shows the first error: a place for a later error would not match it.
        [Fact]
        public void The_first_error_decides_the_place()
        {
            const string script = "exec dbo.p; select nosuch from t";
            var batch = SqlServerScriptSplitter.Split(script)[0];
            var exception = new SqlServerBatchException([
                Error(8134, "Divide by zero error encountered.", line: 3, procedure: "dbo.p"),
                Error(207, "Invalid column name 'nosuch'."),
            ], batch: batch);

            Assert.Null(Describer.OffsetInScript(exception, script, Started()));
        }

        // Never expected for a run's own error; a wrong mark would be worse than none.
        [Fact]
        public void A_batch_that_isnt_at_its_offset_in_the_script_has_no_place()
        {
            var batch = SqlServerScriptSplitter.Split("select nosuch from t")[0];
            var exception = new SqlServerBatchException([Error(207, "Invalid column name 'nosuch'.")], batch: batch);

            Assert.Equal(0, Describer.OffsetInScript(exception, "select nosuch from t", Started()));
            Assert.Null(Describer.OffsetInScript(exception, "select other from t", Started()));
            Assert.Null(Describer.OffsetInScript(exception, "select", Started()));
        }

        [Fact]
        public void An_exception_without_its_batch_has_no_place()
        {
            var exception = new SqlServerBatchException([Error(207, "Invalid column name 'nosuch'.")]);

            Assert.Null(Describer.OffsetInScript(exception, "select nosuch from t", Started()));
        }
    }
}

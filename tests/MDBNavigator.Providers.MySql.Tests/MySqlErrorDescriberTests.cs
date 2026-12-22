using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MySqlConnector;

namespace MDBNavigator.Providers.MySql.Tests
{
    // MySQL's and MariaDB's errors in the mysql client's words, the hint about DELIMITER, their kind for the demo's count, and
    // their place in the script (plan 2.10c). A MySqlException can't be built with an SQLSTATE outside the driver, so these go
    // through MySqlStatementException, which is what the runner makes of the server's own errors.
    public class MySqlErrorDescriberTests
    {
        private static readonly MySqlErrorDescriber Describer = new();
        private static readonly MySqlScriptRules Rules = new(BackslashEscapes: true, AnsiQuotes: false, IsMariaDb: false);

        private static string Near(string text) => "You have an error in your SQL syntax; check the manual that corresponds to your MySQL server "
            + $"version for the right syntax to use near '{text}' at line 1";

        private static MySqlStatement Statement(string script, int index = 0) => MySqlScriptSplitter.Split(script, Rules)[index];

        private static MySqlStatementException Error(int number, string message, MySqlStatement? statement = null, string sqlState = "42000")
            => new(number, sqlState, message, statement ?? Statement("select 1"));

        private static bool HasHint(string script, string text = "", int number = 1064)
            => Describer.Describe(Error(number, Near(text), Statement(script))).EndsWith(MySqlErrorDescriber.DelimiterHint, StringComparison.Ordinal);

        private static StatementStarted Started() => new() { StatementIndex = 0, StatementCount = 1, Line = 1, Offset = 0 };

        [Fact]
        public void An_error_reads_as_in_the_mysql_client()
        {
            Assert.Equal("Error 1146 (42S02): Table 'a.b' doesn't exist",
                Describer.Describe(Error(1146, "Table 'a.b' doesn't exist", sqlState: "42S02")));
        }

        [Fact]
        public void A_lost_connection_has_its_own_text()
        {
            Assert.Equal("The connection to the server was lost while the statement was running.", Describer.Describe(new MySqlConnectionLostException(null)));
            Assert.True(Describer.Recognises(new MySqlConnectionLostException(null)));
        }

        [Fact]
        public void Another_exception_keeps_its_message()
        {
            Assert.Equal("Not a database error.", Describer.Describe(new InvalidOperationException("Not a database error.")));
            Assert.False(Describer.Recognises(new InvalidOperationException()));
        }

        [Theory]
        [InlineData("create procedure p() begin select 1; end")]
        [InlineData("create or replace procedure p() begin select 1; end")]
        [InlineData("/* made by me */ create procedure p() begin select 1; end")]
        [InlineData("-- made by me\ncreate procedure p() begin select 1; end")]
        [InlineData("create definer=`root`@`%` procedure p() begin select 1; end")]
        [InlineData("create definer=`a``b`@`%` procedure p() begin select 1; end")]
        [InlineData("create definer = 'a b'@'%' procedure p() begin select 1; end")]
        [InlineData("create definer=current_user() procedure p() begin select 1; end")]
        [InlineData("create function f() returns int begin return 1; end")]
        [InlineData("create aggregate function f(x int) returns int begin return 1; end")]
        [InlineData("create trigger t before insert on x for each row begin set new.a = 1; end")]
        [InlineData("create event e on schedule every 1 day do begin select 1; end")]
        [InlineData("create package p as function f() returns int; end")]
        [InlineData("create or replace package p as function f() returns int; end")]
        public void A_routine_cut_at_its_first_semicolon_gets_the_hint(string script)
        {
            Assert.True(HasHint(script));
        }

        [Theory]
        [InlineData("create procedure pz() select 1 +;")]
        [InlineData("create function f() returns int;")]
        [InlineData("create table t (a int;")]
        public void A_statement_that_needs_no_delimiter_gets_none(string script)
        {
            Assert.False(HasHint(script));
        }

        [Fact]
        public void The_hint_needs_an_empty_text_a_semicolon_and_the_syntax_error()
        {
            const string script = "create procedure p() begin select 1; end";

            Assert.False(HasHint(script, text: "end"));
            Assert.False(HasHint(script, number: 1065));
            // Under DELIMITER $$ the semicolon didn't end the statement; at the script's end nothing did.
            Assert.False(HasHint("DELIMITER $$\ncreate procedure p() begin select 1 +; end\n$$"));
            Assert.False(HasHint("create procedure p() begin select 1"));
        }

        [Fact]
        public void The_hint_is_added_after_the_message()
        {
            var text = Describer.Describe(Error(1064, Near(""), Statement("create procedure p() begin select 1; end")));

            Assert.StartsWith("Error 1064 (42000): You have an error in your SQL syntax", text);
            Assert.EndsWith("\nHINT: The statement was cut at its first semicolon. Put a line DELIMITER $$ before it, $$ after its end, and a line DELIMITER ; after that.", text);
        }

        // One case per number, each provoked on the server named in the plan (decision 11).
        [Theory]
        [InlineData(1044)]
        [InlineData(1045)]
        [InlineData(1095)]
        [InlineData(1142)]
        [InlineData(1143)]
        [InlineData(1227)]
        [InlineData(1290)]
        [InlineData(1345)]
        [InlineData(1419)]
        [InlineData(1792)]
        [InlineData(1836)]
        [InlineData(3554)]
        public void Errors_that_only_mean_not_allowed_are_PermissionDenied(int number)
        {
            Assert.Equal(DatabaseErrorKind.PermissionDenied, MySqlErrorDescriber.Classify(number));
            Assert.Equal(DatabaseErrorKind.PermissionDenied, Describer.Classify(Error(number, "x")));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(41)]
        [InlineData(42)]
        [InlineData(201)]
        [InlineData(202)]
        [InlineData(1040)]
        [InlineData(1104)]
        [InlineData(1114)]
        [InlineData(1203)]
        [InlineData(1205)]
        [InlineData(1226)]
        [InlineData(1461)]
        [InlineData(1969)]
        [InlineData(3024)]
        public void Errors_of_a_limit_are_LimitReached(int number)
        {
            Assert.Equal(DatabaseErrorKind.LimitReached, MySqlErrorDescriber.Classify(number));
            Assert.Equal(DatabaseErrorKind.LimitReached, Describer.Classify(Error(number, "x")));
        }

        // Mistakes, a deadlock, someone else's KILL QUERY, NOWAIT, LOCAL files; and what the server also says for a name that
        // doesn't exist (1370 a function or procedure, 3530 and 1959 a role).
        [Theory]
        [InlineData(0)]
        [InlineData(1062)]
        [InlineData(1064)]
        [InlineData(1146)]
        [InlineData(1213)]
        [InlineData(1305)]
        [InlineData(1317)]
        [InlineData(1370)]
        [InlineData(1418)]
        [InlineData(1927)]
        [InlineData(1959)]
        [InlineData(3530)]
        [InlineData(3572)]
        [InlineData(3636)]
        [InlineData(3948)]
        [InlineData(4166)]
        public void Other_errors_have_no_kind(int number)
        {
            Assert.Equal(DatabaseErrorKind.Other, MySqlErrorDescriber.Classify(number));
        }

        // 1792 in the read-only transaction of a plan (MySqlExplain) says why; elsewhere (a script's own START TRANSACTION READ
        // ONLY) it says nothing more.
        [Fact]
        public void A_refusal_in_a_plan_s_read_only_transaction_gets_the_hint()
        {
            var statement = Statement("select * from v_writes");
            const string message = "Cannot execute statement in a READ ONLY transaction";

            Assert.Equal("Error 1792 (25006): " + message + MySqlErrorDescriber.ReadOnlyPlanHint,
                Describer.Describe(new MySqlStatementException(1792, "25006", message, statement) { InReadOnlyPlan = true }));
            Assert.Equal("Error 1792 (25006): " + message,
                Describer.Describe(new MySqlStatementException(1792, "25006", message, statement)));
            Assert.DoesNotContain("HINT", Describer.Describe(new MySqlStatementException(1146, "42S02", "Table 'a.b' doesn't exist", statement) { InReadOnlyPlan = true }), StringComparison.Ordinal);
        }

        [Fact]
        public void The_two_lists_share_no_number()
        {
            Assert.Empty(MySqlErrorDescriber.PermissionDeniedNumbers.Intersect(MySqlErrorDescriber.LimitReachedNumbers));
        }

        [Fact]
        public void Another_exception_has_no_kind_and_no_place()
        {
            Assert.Equal(DatabaseErrorKind.Other, Describer.Classify(new InvalidOperationException()));
            Assert.Null(Describer.OffsetInScript(new InvalidOperationException(), "select 1", Started()));
        }

        [Fact]
        public void The_place_of_a_syntax_error_is_in_the_script()
        {
            const string script = "select 1;\nselect * frm t";
            var error = Error(1064, Near("frm t"), Statement(script, 1));

            Assert.Equal(script.IndexOf("frm", StringComparison.Ordinal), Describer.OffsetInScript(error, script, Started()));
        }

        [Fact]
        public void Only_a_syntax_error_has_a_place()
        {
            const string script = "select 1;\nselect * frm t";

            Assert.Null(Describer.OffsetInScript(Error(1146, Near("frm t"), Statement(script, 1)), script, Started()));
        }

        [Fact]
        public void A_script_that_is_not_the_one_that_was_split_has_no_place()
        {
            var error = Error(1064, Near("frm t"), Statement("select 1;\nselect * frm t", 1));

            Assert.Null(Describer.OffsetInScript(error, "select 1;\nselect * xxx t", Started()));
        }

        [Fact]
        public void A_cancelled_run_is_a_cancellation_and_someone_elses_kill_is_not()
        {
            Assert.True(Describer.IsCancellation(new OperationCanceledException()));
            Assert.False(Describer.IsCancellation(Error(1317, "Query execution was interrupted")));
            Assert.False(Describer.IsCancellation(new InvalidOperationException()));
        }
        // MySqlException has no public constructor: the driver builds its own wrappers, with no number.
        private static MySqlException DriversException(string message, Exception inner) => (MySqlException)Activator.CreateInstance(
            typeof(MySqlException), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [message, inner], null)!;

        // The driver wraps the failure of the wait for a result in a MySqlException without a number.
        [Fact]
        public void A_connection_lost_while_waiting_for_a_result_is_recognised_and_described_as_lost()
        {
            var lost = DriversException("Failed to read the result set.", new IOException("Unable to read data from the transport connection."));

            Assert.True(MySqlConnectionLostException.IsLost(lost));
            Assert.Equal(MySqlConnectionLostException.Text, Describer.Describe(lost));
            Assert.True(MySqlConnectionLostException.IsLost(new IOException()));
        }

        // The words that tell the user what to do stay, although the driver wraps an IOException here too.
        [Fact]
        public void A_packet_over_max_allowed_packet_keeps_the_drivers_words()
        {
            const string text = "Error submitting 17MB packet; ensure 'max_allowed_packet' is greater than 17MB.";
            var tooBig = DriversException(text, new IOException("Unable to write data to the transport connection."));

            Assert.False(MySqlConnectionLostException.IsLost(tooBig));
            Assert.Equal(text, Describer.Describe(tooBig));
        }

    }
}

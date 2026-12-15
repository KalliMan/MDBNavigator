using MDBNavigator.Providers.SqlServer;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The parts that need no server; the queries have their tests in SqlServerActivityTests (API tests).
    public class SqlServerActivityReaderTests
    {
        [Theory]
        [InlineData(null, null, null)]
        [InlineData("WRITELOG", null, "WRITELOG")]
        [InlineData("LCK_M_X", "57", "LCK_M_X")]
        [InlineData("LCK_M_X", "57,1204", "LCK_M_X")]
        [InlineData("LCK_M_X", "-2", "LCK_M_X (held by an orphaned distributed transaction)")]
        [InlineData("LCK_M_X", "-2,57", "LCK_M_X (held by an orphaned distributed transaction)")]
        [InlineData("LCK_M_X", "-3", "LCK_M_X (held by a transaction that waits for recovery)")]
        public void WaitText_names_a_blocker_that_is_no_session(string? waitType, string? blockers, string? expected)
            => Assert.Equal(expected, SqlServerActivityReader.WaitText(waitType, blockers));

        [Theory]
        [InlineData(1, "KEY")]
        [InlineData(4999, "KEY (4999)")]
        public void LockTypeText_counts_locks_of_the_same_kind(long locks, string expected)
            => Assert.Equal(expected, SqlServerActivityReader.LockTypeText("KEY", locks));

        [Fact]
        public void Blockers_are_sorted_by_number()
            => Assert.Equal([-2, 57, 1204], SqlServerActivityReader.Blockers("1204,-2,57"));

        // KILL takes no parameter and no condition: the check must stand right before it, on the same id. A session that is
        // still logging in has a key it shares with all others at that moment, so neither the list nor the check takes it.
        [Fact]
        public void TerminateSql_checks_the_session_right_before_the_KILL()
        {
            var sql = SqlServerActivityReader.TerminateSql(57).ReplaceLineEndings(" ");

            Assert.Contains("s.session_id = 57 AND s.is_user_process = 1 AND s.session_id <> @@SPID AND s.login_time > '19010101' AND CONVERT(nvarchar(23), s.login_time, 126) = @SessionKey) BEGIN     KILL 57;", sql);
            Assert.Equal(1, sql.Split("KILL").Length - 1);
            Assert.Contains("FROM sys.dm_exec_sessions s WHERE s.is_user_process = 1 AND s.session_id <> @@SPID AND s.login_time > '19010101';", SqlServerActivityReader.SessionsSql);
        }
    }
}

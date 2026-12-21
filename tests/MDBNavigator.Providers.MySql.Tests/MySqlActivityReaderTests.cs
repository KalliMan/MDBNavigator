using MySqlConnector;

namespace MDBNavigator.Providers.MySql.Tests
{
    // The parts of the server activity reader that need no server (plan 2.10i): the session key, the texts it builds, and that
    // nothing is sent without a key. MySqlActivityTests in the API tests read real servers.
    public class MySqlActivityReaderTests
    {
        private static readonly MySqlServerInfo MySql84 = new(false, new Version(8, 4, 13));

        [Fact]
        public void A_session_key_is_32_hex_digits_and_the_same_for_the_same_session()
        {
            var key = MySqlActivityReader.SessionKey(17, "app", "10.0.0.5:51234", "db1 3306 1");

            Assert.Matches("^[0-9a-f]{32}$", key);
            Assert.Equal(key, MySqlActivityReader.SessionKey(17, "app", "10.0.0.5:51234", "db1 3306 1"));
        }

        // Each part tells two sessions apart: after a restart the number comes again, another user or client can get it, and
        // behind one address there can be several servers.
        [Theory]
        [InlineData(18, "app", "10.0.0.5:51234", "db1 3306 1")]
        [InlineData(17, "other", "10.0.0.5:51234", "db1 3306 1")]
        [InlineData(17, "app", "10.0.0.5:51235", "db1 3306 1")]
        [InlineData(17, "app", "10.0.0.5:51234", "db2 3306 1")]
        [InlineData(17, "app", "10.0.0.5:51234", "db1 3306 2")]
        // The parts are kept apart: moving text from one into the next is another session.
        [InlineData(17, "app\n10.0.0.5:51234", "", "db1 3306 1")]
        public void A_session_key_changes_with_every_part(long pid, string user, string host, string server)
            => Assert.NotEqual(MySqlActivityReader.SessionKey(17, "app", "10.0.0.5:51234", "db1 3306 1"), MySqlActivityReader.SessionKey(pid, user, host, server));

        [Fact]
        public void A_session_without_user_or_host_still_has_a_key()
            => Assert.Matches("^[0-9a-f]{32}$", MySqlActivityReader.SessionKey(5, null, null, "db1 3306 1"));

        [Theory]
        [InlineData(true, "updating", "InnoDB lock wait")]
        [InlineData(true, null, "InnoDB lock wait")]
        [InlineData(false, "Waiting for table metadata lock", "Waiting for table metadata lock")]
        [InlineData(false, "Waiting for table level lock", "Waiting for table level lock")]
        [InlineData(false, "User lock", "User lock")]
        [InlineData(false, "User sleep", "User sleep")]
        [InlineData(false, "executing", null)]
        [InlineData(false, "Sending data", null)]
        [InlineData(false, "", null)]
        [InlineData(false, null, null)]
        public void What_a_session_waits_for(bool lockWait, string? state, string? expected)
            => Assert.Equal(expected, MySqlActivityReader.WaitText(lockWait, state));

        [Theory]
        [InlineData("RECORD", 1, "RECORD")]
        [InlineData("RECORD", 403253, "RECORD (403253)")]
        [InlineData("METADATA TABLE", 2, "METADATA TABLE (2)")]
        public void Many_locks_of_one_kind_are_one_row_with_their_number(string type, long locks, string expected)
            => Assert.Equal(expected, MySqlActivityReader.LockTypeText(type, locks));

        [Theory]
        [InlineData("`smoke`.`t`", "smoke", "t")]
        [InlineData("`smoke`.`odd``name`", "smoke", "odd`name")]
        [InlineData("`my db`.`a.b`", "my db", "a.b")]
        [InlineData("`smoke`.`parts` /* Partition `p1` */", "smoke", "parts")]
        [InlineData("`ünï`.`çödé`", "ünï", "çödé")]
        // Under ANSI_QUOTES MariaDB quotes with " (measured on 11.8).
        [InlineData("\"we.ird\".\"a.b\" /* Partition \"p1\" */", "we.ird", "a.b")]
        [InlineData("\"smoke\".\"odd\"\"name\"", "smoke", "odd\"name")]
        [InlineData("\"smoke\".\"back`tick\"", "smoke", "back`tick")]
        public void MariaDBs_lock_table_is_split_into_database_and_table(string text, string database, string table)
            => Assert.Equal((database, table), MySqlActivityReader.SplitLockTable(text));

        [Theory]
        [InlineData("something else")]
        [InlineData("`smoke`.\"t\"")]
        [InlineData(null)]
        public void A_lock_table_of_another_form_is_kept_whole(string? text)
            => Assert.Equal((null, text), MySqlActivityReader.SplitLockTable(text));

        [Theory]
        [InlineData("KILL QUERY", 1, "KILL QUERY 1;")]
        [InlineData("KILL", 2147483647, "KILL 2147483647;")]
        public void KILL_names_the_number_and_nothing_else(string kill, int pid, string expected)
            => Assert.Equal(expected, MySqlActivityReader.KillSql(kill, pid));

        // The connection was never opened: anything sent would fail with another exception.
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task Nothing_is_stopped_without_the_key_from_the_list(string? key)
        {
            var reader = new MySqlActivityReader(new MySqlConnection(), MySql84);

            Assert.Equal(MySqlActivityReader.KeyRequired, (await Assert.ThrowsAsync<ArgumentException>(() => reader.CancelQuery(5, key))).Message);
            Assert.Equal(MySqlActivityReader.KeyRequired, (await Assert.ThrowsAsync<ArgumentException>(() => reader.TerminateSession(5, key))).Message);
        }
    }
}

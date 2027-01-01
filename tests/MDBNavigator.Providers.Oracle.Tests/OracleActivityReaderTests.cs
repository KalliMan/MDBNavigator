using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleActivityReaderTests
    {
        private const string Server = "FREE db1 1 3";

        [Fact]
        public void A_key_names_the_server_and_the_session()
        {
            var key = OracleSessionKey.Of(51, 4711, "20270101120000", Server);

            Assert.Matches("^[0-9a-f]{32}$", key);
            Assert.True(OracleSessionKey.IsOf(key, Server));
            Assert.False(OracleSessionKey.IsOf(key, "FREE db2 2 3"));
            Assert.Equal(key, OracleSessionKey.Of(51, 4711, "20270101120000", Server));
            // The number of an ended session has another serial number, and after a restart another time.
            Assert.NotEqual(key, OracleSessionKey.Of(51, 4712, "20270101120000", Server));
            Assert.NotEqual(key, OracleSessionKey.Of(51, 4711, "20270101120001", Server));
            Assert.NotEqual(key, OracleSessionKey.Of(52, 4711, "20270101120000", Server));
        }

        [Theory]
        [InlineData("gmm3fr9wgr0r2", "alter system cancel sql '51, 4711, gmm3fr9wgr0r2'")]
        [InlineData(null, "alter system cancel sql '51, 4711'")]
        [InlineData("x' or", "alter system cancel sql '51, 4711'")]
        public void Cancel_names_the_statement(string? sqlId, string expected) => Assert.Equal(expected, OracleActivityReader.CancelSql(51, 4711, sqlId));

        [Fact]
        public void End_session_names_the_serial_number()
            => Assert.Equal("alter system kill session '51,4711' immediate", OracleActivityReader.TerminateSql(51, 4711));

        [Fact]
        public void A_text_comes_in_pieces_and_is_cut()
        {
            Assert.Null(OracleActivityReader.Text(null, null, 10));
            Assert.Equal("ab", OracleActivityReader.Text("a", "b", 10));
            Assert.Equal("abc", OracleActivityReader.Text("abcd", null, 3));
            // Not inside a character.
            Assert.Equal("ab", OracleActivityReader.Text("ab\U0001F600", null, 3));
            Assert.Equal("ab\U0001F600", OracleActivityReader.Text("ab\U0001F600", "c", 4));
        }

        // Only the last try may cancel without an id: it could hit the session's next statement.
        [Theory]
        [InlineData("INACTIVE", "gmm3fr9wgr0r2", false, "Nothing")]
        [InlineData("INACTIVE", null, true, "Nothing")]
        [InlineData("KILLED", "gmm3fr9wgr0r2", false, "Nothing")]
        [InlineData("ACTIVE", null, false, "LookAgain")]
        [InlineData("ACTIVE", "gmm3fr9wgr0r2", false, "TheStatement")]
        [InlineData("ACTIVE", "gmm3fr9wgr0r2", true, "WhateverItRuns")]
        [InlineData("ACTIVE", null, true, "WhateverItRuns")]
        public void Cancel_looks_again_until_it_knows_the_statement(string status, string? sqlId, bool isLastTry, string expected)
            => Assert.Equal(expected, OracleActivityReader.NextStep(status, sqlId, isLastTry).ToString());

        [Theory]
        [InlineData("ACTIVE", true, "active")]
        [InlineData("ACTIVE", false, "active")]
        [InlineData("INACTIVE", true, "idle in transaction")]
        [InlineData("INACTIVE", false, "idle")]
        [InlineData("SNIPED", false, "idle")]
        [InlineData("KILLED", true, "rolling back")]
        [InlineData("KILLED", false, "killed")]
        public void A_state_has_the_other_servers_words(string status, bool hasTransaction, string expected)
            => Assert.Equal(expected, OracleActivityReader.StateOf(status, hasTransaction));

        private static OracleLocks.Row Row(int pid, string type, long id, int held, int wanted = 0, long count = 1)
            => new() { Pid = pid, Type = type, Id = id, Held = held, Wanted = wanted, Count = count };

        private static List<ServerLock> Locks(OracleLocks.Row[] rows, params OracleLocks.Client[] clients)
            => OracleLocks.Build(OracleLocks.Find(rows, clients), [new() { Id = 7, Owner = "APP", Name = "ITEMS" }]);

        private static string[] Texts(IEnumerable<ServerLock> locks)
            => locks.Select(l => $"{l.Pid} {l.LockType} {l.Mode} {l.Granted} {l.Database}.{l.Relation}").ToArray();

        [Fact]
        public void A_wait_comes_first_and_has_the_table_of_its_row()
        {
            var locks = Locks([Row(1, "TM", 7, held: 3), Row(1, "TX", 99, held: 6), Row(2, "TM", 7, held: 3), Row(2, "TX", 99, held: 0, wanted: 6), Row(3, "TM", 7, held: 3)],
                new() { Pid = 1, IsHere = 1, RowObject = 8 }, new() { Pid = 2, IsHere = 1, RowObject = 7, UserName = "APP", Query = new string('x', 600) });

            // Session 3 is no client's. Session 1 isn't waiting, so what it waited for last says nothing.
            Assert.Equal(
            [
                "2 TX (transaction) exclusive False APP.ITEMS", "1 TM (table) row exclusive True APP.ITEMS", "1 TX (transaction) exclusive True .",
                "2 TM (table) row exclusive True APP.ITEMS"
            ], Texts(locks));
            Assert.Equal("APP", locks[0].UserName);
            Assert.Equal(500, locks[0].Query!.Length);
        }

        [Fact]
        public void A_lock_that_waits_to_become_stronger_is_two_and_equal_ones_are_counted()
            => Assert.Equal(["1 TM (table) exclusive False APP.ITEMS", "1 TM (table) share True APP.ITEMS", "1 UL (user lock) (3) exclusive True .", "1 XY (2) 9 True ."],
                Texts(Locks([Row(1, "TM", 7, held: 4, wanted: 6), Row(1, "UL", 1, held: 6), Row(1, "UL", 2, held: 6, count: 2), Row(1, "XY", 1, held: 9, count: 2)],
                    new OracleLocks.Client { Pid = 1, IsHere = 1 })));

        // The same number is another object there.
        [Fact]
        public void A_session_of_another_container_has_no_names()
            => Assert.Equal(["1 TX (transaction) exclusive False .", "1 TM (table) row exclusive True ."],
                Texts(Locks([Row(1, "TM", 7, held: 3), Row(1, "TX", 9, held: 0, wanted: 6)], new OracleLocks.Client { Pid = 1, IsHere = 0, RowObject = 7 })));

        // Each partition has a lock and a number of its own, and the table's name. Locks without a name stay apart.
        [Fact]
        public void The_locks_of_a_tables_partitions_are_one()
        {
            var found = OracleLocks.Find(
                [Row(1, "TM", 7, held: 3), Row(1, "TM", 8, held: 3), Row(1, "TM", 9, held: 3, count: 2), Row(1, "TM", 20, held: 3), Row(1, "TM", 21, held: 3), Row(2, "TM", 8, held: 3)],
                [new() { Pid = 1, IsHere = 1 }, new() { Pid = 2, IsHere = 1 }]);

            var locks = OracleLocks.Build(found, new[] { 7, 8, 9 }.Select(id => new OracleLocks.NamedObject { Id = id, Owner = "APP", Name = "PARTS" }).ToList());

            Assert.Equal(
            [
                "1 TM (table) (4) row exclusive True APP.PARTS", "1 TM (table) row exclusive True .", "1 TM (table) row exclusive True .",
                "2 TM (table) row exclusive True APP.PARTS"
            ], Texts(locks));
        }

        [Fact]
        public void The_list_has_an_end()
            => Assert.Equal(OracleLocks.MaxLocks, Locks(Enumerable.Range(1, 1500).Select(id => Row(1, "TM", id, held: 3)).ToArray(), new OracleLocks.Client { Pid = 1, IsHere = 1 }).Count);
    }
}

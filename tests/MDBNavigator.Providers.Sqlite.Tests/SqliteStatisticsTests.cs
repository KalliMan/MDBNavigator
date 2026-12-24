using System.Diagnostics;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public sealed class SqliteStatisticsTests : IDisposable
    {
        private const string Plan = "explain query plan select * from t where x = 1 and y = 1;";

        private readonly SqliteTestFiles _files = new();

        public void Dispose() => _files.Dispose();

        // Two columns with an index each: the statistics say which one finds fewer rows. Without them SQLite takes the last one, j.
        private static string Analyzed(string best) => $"""
            create table t (x, y); create index i on t (x); create index j on t (y); insert into t values (1, 2); analyze; delete from sqlite_stat1;
            insert into sqlite_stat1 values ('t', 'i', '20000 {(best == "i" ? 1 : 10000)}'), ('t', 'j', '20000 {(best == "j" ? 1 : 10000)}');
            """;

        private static string Computed(string column, string names = "tbl, idx") => Analyzed("i") + $"""
            pragma writable_schema = on;
            update sqlite_schema set sql = 'CREATE TABLE sqlite_stat1 ({names}, o, stat as ({column.Replace("'", "''")}))' where name = 'sqlite_stat1';
            """;

        private string PlanOf(string sql)
        {
            var name = $"{Guid.NewGuid()}.db";
            _files.Create(name, sql);
            using var connection = _files.Open().Open(name);
            using var command = connection.CreateCommand();
            command.CommandText = Plan;
            using var rows = command.ExecuteReader();
            Assert.True(rows.Read());
            return rows.GetString(3);
        }

        [Fact]
        public void The_statistics_of_ANALYZE_are_used()
        {
            Assert.Equal("SEARCH t USING INDEX i (x=?)", PlanOf(Analyzed("i")));
            Assert.Equal("SEARCH t USING INDEX i (x=?)", PlanOf(Analyzed("i") + "create view v as select * from sqlite_stat1;"));
            // Only the statistics' own table counts, not a text that mentions it.
            Assert.Equal("SEARCH t USING INDEX i (x=?)", PlanOf(Analyzed("i") + "create table n (x /* sqlite_stat1 */); create index nx on n (x) where x > 'sqlite_stat1';"));
            Assert.Equal("SEARCH t USING INDEX j (y=?)", PlanOf(Analyzed("j")));
        }

        [Fact]
        public void Statistics_that_are_computed_are_not_read()
            => Assert.Equal("SEARCH t USING INDEX j (y=?)", PlanOf(Computed("'20000 ' || iif(idx = 'i', 1, 10000)")));

        // ANALYZE makes none, so somebody else wrote it.
        [Fact]
        public void Statistics_with_an_index_are_not_read()
            => Assert.Equal("SEARCH t USING INDEX j (y=?)", PlanOf(Analyzed("i") + """
                create table n (x); create index nx on n (x); pragma writable_schema = on;
                update sqlite_schema set tbl_name = 'sqlite_stat1', sql = 'CREATE INDEX nx ON sqlite_stat1(tbl)' where name = 'nx';
                """));

        // One call of a function that SQLite can't interrupt, 6 seconds long. Neither the list nor an opening may make it.
        [Theory]
        [InlineData("tbl, idx")]
        [InlineData("TBL, IDX")]
        [InlineData("\"Tbl\", [iDx]")]
        public void A_long_function_in_the_statistics_is_not_called(string names)
        {
            _files.Create("a.db", Computed("instr(hex(zeroblob(500000)), hex(zeroblob(100000)) || '1')", names));
            var folder = _files.Open();
            var clock = Stopwatch.StartNew();

            Assert.Equal(["a.db"], folder.Databases());
            using (var connection = folder.Open("a.db"))
            {
                Assert.Equal(1L, SqliteTestFiles.Run(connection, "select count(*) from t;"));
            }

            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 3);
        }

        // The PRAGMA that the app needs for it stays its own.
        [Fact]
        public void Nobody_else_may_reset_the_tables()
        {
            _files.Create("a.db", Analyzed("i"));
            using var connection = _files.Open().Open("a.db");

            Assert.ThrowsAny<Exception>(() => SqliteTestFiles.Run(connection, "pragma writable_schema = reset;"));
        }
    }
}

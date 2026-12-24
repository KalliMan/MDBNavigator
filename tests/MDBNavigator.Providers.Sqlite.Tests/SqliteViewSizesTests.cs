namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Which views SQLite may be asked about: from the texts alone, no file. SqliteCompletionTests does it with one.
    public class SqliteViewSizesTests
    {
        private static string[] Readable(params (string Name, string Sql)[] views)
            => Look([], views).Select(view => view.Name).ToArray();

        private static IReadOnlyList<SqliteViewSizes.View> Look(string[] tables, params (string Name, string Sql)[] views)
            => SqliteViewSizes.Readable(views.Select(view => (view.Name, $"CREATE VIEW \"{view.Name}\" AS {view.Sql}")).ToList(), tables);

        // Each view reads the one before it as often as asked.
        private static (string, string)[] Chain(int views, int times)
            => Enumerable.Range(0, views).Select(i => ($"v{i}", i == 0 ? "select 1 as x" : $"select 1 as x from {string.Join(", ", Enumerable.Repeat($"v{i - 1}", times).Select((view, j) => $"{view} t{j}"))}")).ToArray();

        [Fact]
        public void A_view_comes_after_the_ones_it_reads()
        {
            Assert.Equal(["c", "b", "A", "d"], Readable(("A", "select * from B join c"), ("b", "select * from main.\"C\""), ("c", "select 1"), ("d", "select 2")));
        }

        // The number of SELECTs doubles with each: 1, 3, 7, … 127, 255.
        [Fact]
        public void Views_that_grow_too_large_are_left_out()
        {
            Assert.Equal(["v0", "v1", "v2", "v3", "v4", "v5", "v6"], Readable(Chain(30, 2)));
        }

        [Fact]
        public void A_long_chain_is_read_up_to_the_limit()
        {
            Assert.Equal(SqliteViewSizes.MaxSelects, Readable(Chain(100_000, 1)).Length);
        }

        [Fact]
        public void The_length_of_the_texts_counts_too()
        {
            var filler = new string('x', 200_000);
            Assert.Equal(["a", "b"], Readable(("a", $"select '{filler}' as x"), ("b", $"select '{filler}' as x from a"), ("c", $"select '{filler}' as x from b")));
        }

        [Fact]
        public void A_view_that_reads_itself_is_left_out_with_those_that_read_it()
        {
            Assert.Equal(["fine"], Readable(("a", "select * from b"), ("b", "select * from a"), ("c", "select * from a"), ("self", "select * from self"), ("fine", "select 1")));
        }

        // Of the columns that all its * stand for, and of the places where its words have to be looked for.
        [Theory]
        [InlineData("select * from t", 2_000, true)]
        [InlineData("select a.*, b.* from t a, t b", 2_000, true)]
        [InlineData("select *, *, *, *, *, *, *, *, *, *, * from t", 2_000, false)]
        [InlineData("select *, *, *, *, *, *, *, *, *, *, * from t", 200, true)]
        [InlineData("with e as (select * from t) select * from e a, e b, e c, e d, e f, e g", 2_000, false)]
        public void Stars_count_with_the_columns_they_stand_for(string sql, int columns, bool isSmall)
        {
            var view = Assert.Single(Look(["T"], ("v", sql)));

            Assert.Equal(isSmall, view.IsSmall(name => name == "T" ? columns : 0));
        }

        [Theory]
        [InlineData(1_000, true)]
        [InlineData(30_000, false)]
        public void Words_count_with_the_columns_they_are_looked_for_in(int words, bool isSmall)
        {
            var view = Assert.Single(Look(["T"], ("v", $"select 1 from t where 1 in ({string.Concat(Enumerable.Repeat("x + ", words))}x)")));

            Assert.Equal(isSmall, view.IsSmall(_ => 2_000));
        }

        // Neither is in the list of the file's views, so what they are can't be told.
        [Fact]
        public void A_view_that_reads_something_unknown_is_left_out()
        {
            Assert.Equal(["fine"], Readable(("h", "select * from sqlite_h"), ("u", $"select * from \"n{(char)0xFFFD}\""), ("fine", "select x as sqlite_h")));
        }

        // They are known when nothing else in the file has a name like theirs.
        [Fact]
        public void SQLites_own_tables_count_as_what_they_are()
        {
            (string, string)[] views = [("a", "select sqlite_version() as x from sqlite_schema, sqlite_stat1"), ("b", "select * from sqlite_stat4"), ("c", "select sqlite_version() as x")];

            Assert.Equal(["a", "c"], Look([.. SqliteViewSizes.OwnTables.Keys], views).Select(view => view.Name));
            Assert.Equal([("SQLITE_SCHEMA", 1L), ("SQLITE_STAT1", 1L)], Look([.. SqliteViewSizes.OwnTables.Keys], views)[0].Reads);
            Assert.Equal(["c"], Readable(views));
        }

        [Fact]
        public void It_ends_when_it_is_stopped()
        {
            Assert.Throws<OperationCanceledException>(() => SqliteViewSizes.Readable([("v", "create view v as select 1")], [], new CancellationToken(true)));
        }

        // Each is read twice by the next, inside one view: 2 to the power of 9 times the first.
        [Fact]
        public void Common_table_expressions_multiply_what_they_read()
        {
            string With(int count) => "with e0 as (select * from small)" + string.Concat(Enumerable.Range(1, count).Select(i => $", e{i}(x) as not materialized (select 1 from e{i - 1} a, e{i - 1} b)")) + $" select * from e{count}";

            Assert.Equal(["small", "few"], Readable(("small", "select 1 as x"), ("few", With(3)), ("many", With(9))));
        }

        // big reads much. Its name counts where SQLite reads a table, and nowhere else.
        [Theory]
        [InlineData("select 1 from big", 1)]
        [InlineData("select 1 from t, main.big b, \"BIG\"", 2)]
        [InlineData("select 1 from t natural left join big on t.x = big.x, big as c", 2)]
        [InlineData("select 1 from t join u on (t.x, 1) = (u.x, 2), big", 1)]
        [InlineData("select 1 from t window, big", 1)]
        [InlineData("select 1 from ((big b join t) cross join (u, big))", 2)]
        [InlineData("select 1 from (select x, big from t), big", 1)]
        [InlineData("select 1 from json_each(x, big), big", 1)]
        [InlineData("select 1 from (values (1, big), (2, big)), 'big'", 1)]
        [InlineData("select x in big, big from t where x not in main.big", 2)]
        [InlineData("select 1 from t where x is not distinct from big", 0)]
        [InlineData("select 1 union select x from t union select x, y from u, big", 1)]
        [InlineData("select id, big, title big, coalesce(big, 1), big.x from t as big where big = 1 group by x, big having x > big order by x, big limit 1, big", 0)]
        [InlineData("select sum(x) over (partition by big, big order by x, big), big from t window w as (order by x, big)", 0)]
        public void A_name_counts_only_where_a_table_can_stand(string sql, int places)
        {
            Assert.Equal(places, Look(["T", "U", "BIG"], ("v", sql)).Single().Reads.Where(read => read.Key == "BIG").Sum(read => read.Places));
        }

        [Fact]
        public void A_byte_order_mark_is_a_blank_for_SQLite()
        {
            Assert.Empty(Readable(("v", $"select 1 from{(char)0xFEFF}big")));
        }

        // A name in quotes or in capitals is the same; a column and an alias aren't a table.
        [Fact]
        public void Only_places_where_a_table_may_stand_count()
        {
            var big = Chain(7, 2);

            Assert.DoesNotContain("reads", Readable([.. big, ("reads", "select * from [V6] a, `v6` b")]));
            Assert.Contains("reads", Readable([.. big, ("reads", "select t.v6, v6.x, 1 as v6 from v6 /* v6 v6 */ join t")]));
        }

        [Fact]
        public void Texts_of_nothing_but_brackets_take_no_time()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Readable(("a", new string('(', 400_000)), ("b", string.Concat(Enumerable.Repeat(") as (", 60_000))));

            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
        }
    }
}

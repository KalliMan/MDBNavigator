namespace MDBNavigator.Providers.Sqlite.Tests
{
    public class SqliteTableConstraintsTests
    {
        private static (string Name, string Type)[] Read(string createTable)
            => SqliteTableConstraints.Read(createTable).Select(constraint => (constraint.ConstraintName, constraint.ConstraintType)).ToArray();

        [Theory]
        [InlineData("create table t(a unique on conflict replace)", true)]
        [InlineData("create table t(a, b, unique(a, b) ON /* so */\n-- and\nCONFLICT ignore)", true)]
        [InlineData("create table conflict_free(a unique, conflict, \"on conflict\")", false)]
        [InlineData("create table t(a default 'on conflict' /* on conflict */, b references p on delete cascade)", false)]
        public void A_rule_for_conflicts_is_two_words(string createTable, bool expected)
            => Assert.Equal(expected, SqliteTableConstraints.HasConflictRule(createTable));

        [Fact]
        public void Names_conditions_and_comments_are_read_from_the_text()
        {
            const string sql = """
                CREATE TABLE [order line](order_id int, line int not null default (1+2), customer_id int constraint fk_cust references customer(id) on delete set null, price numeric(10,2) check(price>0), total as (price*2) stored,
                  -- a comment, with ( and , in it
                  constraint pk_line primary key (order_id, line), unique(customer_id , price), foreign key(customer_id) references customer /* x) */ (id) deferrable initially deferred, check (length('a''),(') > 0)) without rowid
                """;

            Assert.Equal(
                new[]
                {
                    ("pk_line", "PRIMARY KEY"),
                    ("(customer_id , price)", "UNIQUE"),
                    ("(customer_id) → customer", "FOREIGN KEY"),
                    ("fk_cust", "FOREIGN KEY"),
                    ("(length('a''),(') > 0)", "CHECK"),
                    ("(price>0)", "CHECK"),
                },
                Read(sql));
        }

        [Fact]
        public void A_columns_own_constraints_are_about_that_column()
        {
            Assert.Equal(new[] { ("(id)", "PRIMARY KEY"), ("(email)", "UNIQUE") }, Read("CREATE TABLE t(id integer primary key, email text unique)"));
        }

        [Fact]
        public void A_quoted_word_is_a_name_and_not_the_keyword()
        {
            Assert.Empty(Read("CREATE TABLE t(\"check\" text, x)"));
        }

        [Fact]
        public void A_name_before_an_unlisted_constraint_is_not_used_for_the_next_one()
        {
            Assert.Equal(new[] { ("(x)", "UNIQUE") }, Read("CREATE TABLE t(x int CONSTRAINT n NOT NULL UNIQUE)"));
        }

        [Fact]
        public void A_long_condition_is_cut()
        {
            var condition = $"(x <> '{new string('a', 200)}')";

            var found = Assert.Single(Read($"CREATE TABLE t(x check {condition})"));

            Assert.Equal(condition[..99] + "…", found.Name);
        }

        [Theory]
        [InlineData("CREATE VIRTUAL TABLE t USING fts5(unique, check)")]
        [InlineData("")]
        [InlineData("CREATE TABLE t(a int, b text check(")]
        [InlineData("CREATE TABLE t(a int references")]
        [InlineData("CREATE TABLE t(a int, constraint")]
        [InlineData("CREATE TABLE t(a int, foreign key (")]
        [InlineData("CREATE TABLE t(a 'x")]
        public void Text_without_readable_constraints_gives_no_error(string sql)
        {
            SqliteTableConstraints.Read(sql);
        }
    }
}

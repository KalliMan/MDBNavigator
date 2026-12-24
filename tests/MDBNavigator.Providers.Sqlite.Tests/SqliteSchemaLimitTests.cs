using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Files whose tables and views cost much to open, and scripts that would make one.
    public sealed class SqliteSchemaLimitTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();

        public SqliteSchemaLimitTests()
        {
            _files.Create("a.db", "create table t(id integer primary key, x)");
        }

        public void Dispose() => _files.Dispose();

        private static string Ones(int bytes) => "select 1 in (" + string.Join(',', Enumerable.Repeat("1", bytes / 2)) + ")";

        private static string Views(int count, int bytes) => string.Concat(Enumerable.Range(0, count).Select(i => $"create view v{i} as {Ones(bytes)};"));

        private async Task<(int Finished, Exception? Error)> RunAsync(string script)
        {
            var finished = 0;
            try
            {
                var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0 };
                await foreach (var item in new SqliteQueryRunner(_files.Open(allowWrites: true), places, "a.db").StreamQuery(script, 100))
                {
                    finished += item is StatementFinished ? 1 : 0;
                }
                return (finished, null);
            }
            catch (Exception ex)
            {
                return (finished, ex);
            }
        }

        private long Objects()
        {
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            return (long)SqliteTestFiles.Run(connection, "select count(*) from sqlite_schema")!;
        }

        // Without a limit 460 MB, at each look at the folder.
        [Fact]
        public void A_file_that_costs_too_much_is_listed_and_says_why_it_does_not_open()
        {
            _files.Create("many.db", "begin;" + Views(60, 300_000) + "commit");
            _files.Create("long.db", $"create view v as {Ones(1_200_000)}");
            foreach (var allowWrites in new[] { false, true })
            {
                var folder = _files.Open(allowWrites: allowWrites);
                raw.sqlite3_memory_highwater(1);
                var before = raw.sqlite3_memory_used();
                Assert.Equal(["a.db", "long.db", "many.db"], folder.Databases());
                foreach (var name in new[] { "many.db", "long.db" })
                {
                    Assert.Equal(SqliteSchemaLimit.FileTooLarge, Assert.Throws<SqliteFileException>(() => folder.Open(name)).Message);
                    if (allowWrites)
                    {
                        Assert.Equal(SqliteSchemaLimit.FileTooLarge, Assert.Throws<SqliteFileException>(() => folder.Open(name, write: true, out _)).Message);
                    }
                }
                Assert.InRange(raw.sqlite3_memory_highwater(0) - before, 1, 300_000_000);
            }
        }

        [Fact]
        public void An_ordinary_large_file_opens_and_has_its_usual_limits_back()
        {
            _files.Create("large.db", "begin;" + string.Concat(Enumerable.Range(0, 1_000).Select(i =>
                $"create table table_number_{i}(id integer primary key, {string.Join(',', Enumerable.Range(0, 90).Select(j => $"column_{j} varchar(20) not null default 'x'"))});")) + "commit");
            using var connection = _files.Open().Open("large.db");
            Assert.True(raw.sqlite3_limit(connection.Handle, raw.SQLITE_LIMIT_SQL_LENGTH, -1) > 1_000_000);
            Assert.Equal(1L, SqliteTestFiles.Run(connection, $"select 1 /* {new string('x', 1_100_000)} */"));
        }

        [Theory]
        [InlineData(1, 600_000, 0)]
        [InlineData(12, 400_000, 1)]
        [InlineData(100, 90_000, 5)]
        public async Task A_script_can_not_make_such_a_file(int count, int bytes, int atLeast)
        {
            foreach (var script in new[] { Views(count, bytes), "begin;" + Views(count, bytes) + "commit" })
            {
                var isOneTransaction = script.StartsWith("begin");
                var (finished, error) = await RunAsync(script);
                Assert.Equal(SqliteSchemaLimit.ChangeTooLarge, Assert.IsType<SqliteFileException>(error).Message);
                finished -= isOneTransaction ? 1 : 0;
                Assert.InRange(finished, atLeast, count - 1);
                Assert.Equal(isOneTransaction ? 1 : finished + 1, Objects());
                using (_files.Open(allowWrites: true).Open("a.db"))
                {
                }
                // What is there can be dropped, and the rest still works.
                Assert.Null((await RunAsync("drop view if exists v0; create table n(a); alter table n rename to m; drop table m")).Error);
                _files.Create("a.db", string.Concat(Enumerable.Range(0, count).Select(i => $"drop view if exists v{i};")));
            }
        }

        // The new name stands in the view 900 times.
        [Fact]
        public async Task Renaming_can_not_make_one_either()
        {
            var view = "create view v as select " + string.Join('+', Enumerable.Repeat("x", 900)) + " as y from t";
            var (finished, error) = await RunAsync($"{view}; alter table t rename column x to {new string('n', 1000)}");
            Assert.Equal(1, finished);
            Assert.Equal(SqliteSchemaLimit.ChangeTooLarge, Assert.IsType<SqliteFileException>(error).Message);
            Assert.Equal(2, Objects());
        }

        // A file with these tables is taken for the app's own database: it would vanish for everyone.
        [Theory]
        [InlineData("create table data_protection_keys(x); create table Saved_Connections(x)", 1)]
        [InlineData("create table a(x); create table saved_connections(x); alter table a rename to data_protection_keys", 2)]
        [InlineData("begin; create table data_protection_keys(x); create table saved_connections as select 1; commit", 2)]
        // A byte order mark doesn't hide the word CREATE.
        [InlineData("select 1;\uFEFFcreate table data_protection_keys(x);\uFEFFcreate table saved_connections(x)", 2)]
        public async Task A_script_can_not_make_the_file_vanish(string script, int finished)
        {
            var (done, error) = await RunAsync(script);
            Assert.Equal(finished, done);
            Assert.EndsWith("and nobody could open it here any more. The statement was undone.", new SqliteErrorDescriber(allowWrites: true).Describe(Assert.IsType<SqliteFileException>(error)));
            Assert.Equal(DatabaseErrorKind.Other, new SqliteErrorDescriber(allowWrites: true).Classify(error));
            Assert.Equal(["a.db"], _files.Open(allowWrites: true).Databases());
            Assert.Null((await RunAsync("create temp table n(x); insert into n values (1); create view data_protection_keys2 as select 1")).Error);
        }

        // Should a statement ever get past the look at its first word, SQLite refuses it.
        [Theory]
        [InlineData("create table a(x)")]
        [InlineData("create view a as select 1")]
        [InlineData("create index a on t(x)")]
        [InlineData("create trigger a after insert on t begin select 1; end")]
        [InlineData("alter table t rename to u")]
        public async Task Nothing_changes_the_tables_without_the_guard(string sql)
        {
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0 };
            var work = await SqliteWork.StartAsync(places, _files.Open(allowWrites: true), "a.db", write: true, work =>
            {
                work.Execute("ANALYZE");
                work.Execute("DROP TABLE sqlite_stat1");
                Assert.Equal(raw.SQLITE_AUTH, Assert.Throws<SqliteFileException>(() => work.Execute(sql)).SqliteErrorCode);
                work.SchemaGuard!.Begin();
                work.Execute(sql);
                work.SchemaGuard.End("CREATE", sql.Length);
                Assert.Equal(raw.SQLITE_AUTH, Assert.Throws<SqliteFileException>(() => work.Execute("create table b(x)")).SqliteErrorCode);
            }, null, default);
            await work.Done;
        }

        // It changes nothing, so the guard has nothing to look at.
        [Theory]
        [InlineData("create table a(x)")]
        [InlineData("create view a as select 1")]
        [InlineData("create unique index a on t(x)")]
        [InlineData("alter table t rename to u")]
        public async Task An_EXPLAIN_of_such_a_statement_runs(string sql)
        {
            var (finished, error) = await RunAsync($"explain {sql}; explain query plan {sql}; begin; explain {sql}; commit");
            Assert.Null(error);
            Assert.Equal(5, finished);
            Assert.Equal(1L, Objects());
            // Only itself.
            (_, error) = await RunAsync("explain create virtual table f using fts5(x)");
            Assert.Equal(raw.SQLITE_AUTH, Assert.IsType<SqliteFileException>(error).SqliteErrorCode);
        }

        // SQLite reads them whole at each opening.
        [Theory]
        [InlineData("insert into sqlite_stat1 values ('t', 'i', '1')")]
        [InlineData("insert into sqlite_stat1 select 't', 'i', '1' from t")]
        [InlineData("update SQLITE_STAT1 set stat = '1'")]
        [InlineData("replace into main.sqlite_stat1 values ('t', 'i', '1')")]
        [InlineData("insert into t values (9, 9)")]
        public async Task Statistics_are_only_made_by_ANALYZE(string sql)
        {
            _files.Create("a.db", "create index i on t(x); insert into t values (1, 1), (2, 2)");
            var (finished, error) = await RunAsync("analyze; insert into t values (3, 3); analyze t; alter table t rename to u; alter table u rename to t; delete from sqlite_stat1; analyze; drop table sqlite_stat1; analyze");
            Assert.Null(error);
            Assert.Equal(9, finished);
            // Also through a trigger that another program made.
            _files.Create("a.db", "create trigger tr after insert on t begin insert into sqlite_stat1 values ('t', 'i', '1'); end");
            (_, error) = await RunAsync(sql);
            Assert.Equal(SqliteWork.StatisticsByHand, new SqliteErrorDescriber(allowWrites: true).Describe(Assert.IsType<SqliteFileException>(error)));
        }

        // SQLite ends the reading of its statistics at the limit and says nothing: the file would open, after 5 seconds, each time.
        [Fact]
        public void An_opening_that_was_stopped_without_an_error_counts_too()
        {
            using var connection = _files.Open().Open("a.db");
            var error = Assert.Throws<SqliteFileException>(() => SqliteSchemaLimit.WhileOpening(connection.Handle!, _ =>
                Assert.Equal(raw.SQLITE_INTERRUPT, raw.sqlite3_exec(connection.Handle, "with recursive r(x) as (select 1 union all select x + 1 from r) select count(*) from r"))));
            Assert.Equal(SqliteSchemaLimit.FileTooLarge, error.Message);
        }

        // Looking at a large file after each statement would take longer than the statements.
        [Fact]
        public async Task Thousands_of_tables_can_be_made()
        {
            var (finished, error) = await RunAsync("begin;" + string.Concat(Enumerable.Range(0, 5000).Select(i => $"create table n{i}(id integer primary key, a text, b text, c text);")) + "commit");
            Assert.Null(error);
            Assert.Equal(5002, finished);
        }
    }
}

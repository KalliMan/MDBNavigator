using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using SQLitePCL;
using System.Text.Json;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // The plan of one statement, from the script to the JSON that the UI reads (sqlitePlan.ts).
    public sealed class SqliteExplainTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();
        private readonly SqliteWorkPlaces _places = new(new SqliteOptions { MaxConcurrentQueries = 1, MaxValueBytes = 1_000_000, MaxMemoryBytes = 64 * 1024 * 1024 });

        public SqliteExplainTests()
        {
            _files.Create("a.db", """
                create table film(id integer primary key, title text, lang int);
                create index ix_lang on film(lang);
                create table copy(id integer primary key, film_id int references film on delete cascade);
                create table log(x);
                create trigger logged after insert on film begin insert into log select title from film where lang = new.lang; end;
                """);
        }

        public void Dispose() => _files.Dispose();

        private async Task<List<QueryStreamItem>> RunAsync(string script, bool analyze = false, int? maxRowBytes = null, CancellationToken ct = default,
            Action<StatementStarted>? onStarted = null)
        {
            var items = new List<QueryStreamItem>();
            await foreach (var item in new SqliteQueryRunner(_files.Open(), _places, "a.db").StreamPlan(script, analyze, null, maxRowBytes, ct))
            {
                items.Add(item);
                if (item is StatementStarted started)
                {
                    onStarted?.Invoke(started);
                }
            }
            return items;
        }

        // "id<parent: detail" for each step.
        private async Task<string[]> StepsAsync(string script)
        {
            var batch = Assert.IsType<QueryBatch>((await RunAsync(script))[1]);
            using var plan = JsonDocument.Parse(Assert.IsType<string>(Assert.Single(Assert.Single(batch.Rows))));
            return plan.RootElement.EnumerateArray()
                .Select(step => $"{step.GetProperty("id").GetInt32()}<{step.GetProperty("parent").GetInt32()}: {step.GetProperty("detail").GetString()}").ToArray();
        }

        private async Task<string> RefusedAsync(string script, bool analyze = false, int? maxRowBytes = null)
            => (await Assert.ThrowsAsync<InvalidScriptException>(() => RunAsync(script, analyze, maxRowBytes))).Message;

        // A plan prepares the statement and runs nothing, also where the file may be changed.
        [Fact]
        public async Task A_plan_of_a_delete_changes_nothing_in_a_writable_folder()
        {
            using (var connection = SqliteTestFiles.Connect(_files["a.db"]))
            {
                SqliteTestFiles.Run(connection, "insert into film(title, lang) values ('a', 1), ('b', 2); insert into copy(film_id) values (1);");
            }
            var before = File.ReadAllBytes(_files["a.db"]);
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true });
            var items = new List<QueryStreamItem>();

            await foreach (var item in new SqliteQueryRunner(_files.Open(allowWrites: true), places, "a.db").StreamPlan("delete from film", false))
            {
                items.Add(item);
            }

            Assert.IsType<QueryBatch>(items[1]);
            Assert.Equal(before, File.ReadAllBytes(_files["a.db"]));
            using var after = SqliteTestFiles.Connect(_files["a.db"]);
            Assert.Equal(2L, SqliteTestFiles.Run(after, "select count(*) from film"));
            Assert.Equal(["a.db"], Directory.GetFiles(_files.Folder, "a.db*").Select(Path.GetFileName));
        }

        [Fact]
        public async Task A_plan_is_one_value()
        {
            var items = await RunAsync("\n-- the films\nselect * from film;");

            Assert.Equal(2, items.Count);
            var started = Assert.IsType<StatementStarted>(items[0]);
            Assert.Equal((0, 1, 3, 1), (started.StatementIndex, started.StatementCount, started.Line, started.Offset));
            var batch = Assert.IsType<QueryBatch>(items[1]);
            Assert.True(batch.IsFirstBatch && batch.IsLastBatch && !batch.Truncated);
            Assert.Equal(new ColumnInfo("QUERY PLAN", DbTypeCategory.Json, "sqlite-json"), Assert.Single(batch.Columns!));
            Assert.Equal("""[{"id":1,"parent":0,"detail":"SCAN film"}]""", batch.Rows[0][0]);
        }

        [Fact]
        public async Task Steps_name_the_step_they_belong_to()
        {
            Assert.Equal(["1<0: CO-ROUTINE x", "2<1: SCAN film", "3<1: USE TEMP B-TREE FOR GROUP BY", "4<0: SCAN x", "5<0: USE TEMP B-TREE FOR ORDER BY"],
                await StepsAsync("with x as (select title, count(*) n from film group by title) select * from x where n > 1 order by n"));
            Assert.Equal(["1<0: SCAN é\"😀"], await StepsAsync("select * from film as \"é\"\"😀\""));
        }

        // Each trigger is a program of its own, whose steps have the same numbers in SQLite as the statement's.
        [Fact]
        public async Task Triggers_and_foreign_key_actions_have_steps_of_their_own()
        {
            Assert.Equal(["1<0: SCAN copy", "2<0: -- TRIGGER logged", "3<2: SEARCH film USING INDEX ix_lang (lang=?)"],
                await StepsAsync("insert into film values (1, 'a', 1)"));
            Assert.Equal(["1<0: SEARCH film USING INTEGER PRIMARY KEY (rowid=?)", "2<0: SCAN copy", "3<0: -- FOREIGN KEY ACTION", "4<3: SCAN copy"],
                await StepsAsync("delete from film where id = 1"));
        }

        [Theory]
        [InlineData("insert into log values (1)")]
        [InlineData("delete from log")]
        public async Task A_statement_can_have_no_steps(string sql) => Assert.Empty(await StepsAsync(sql));

        [Theory]
        [InlineData("values (1), (2)")]
        [InlineData("/* c */ replace into log values (1)")]
        [InlineData("update film set title = 'x' where id = 1 returning id")]
        [InlineData("with x as (select 1) delete from film where id in x")]
        public async Task What_can_be_explained(string sql) => Assert.IsType<QueryBatch>((await RunAsync(sql))[1]);

        [Theory]
        [InlineData("", SqliteExplain.NoStatementMessage)]
        [InlineData(" -- nothing\n;", SqliteExplain.NoStatementMessage)]
        [InlineData("select 1; select 2", SqliteExplain.SeveralStatementsMessage)]
        [InlineData("explain select 1", SqliteExplain.AlreadyExplainMessage)]
        [InlineData("EXPLAIN QUERY PLAN select 1", SqliteExplain.AlreadyExplainMessage)]
        [InlineData("create table z as select 1", SqliteExplain.NotExplainableMessage)]
        [InlineData("begin", SqliteExplain.NotExplainableMessage)]
        [InlineData("pragma table_info(film)", SqliteExplain.NotExplainableMessage)]
        [InlineData("query plan select 1", SqliteExplain.NotExplainableMessage)]
        [InlineData("(select 1)", SqliteExplain.NotExplainableMessage)]
        public async Task What_can_not_be_explained_is_refused(string script, string message) => Assert.Equal(message, await RefusedAsync(script));

        [Fact]
        public async Task There_is_no_explain_analyze()
        {
            Assert.Equal(SqliteExplain.NoAnalyzeMessage, await RefusedAsync("select 1", analyze: true));
            Assert.Equal(SqliteExplain.NoAnalyzeMessage, await RefusedAsync("select 1; select 2", analyze: true));
        }

        // The place is where >> stands: what the app puts in front isn't counted.
        [Theory]
        [InlineData("select * >>frm film", "near \"frm\": syntax error")]
        [InlineData(" -- é😀\r\nselect\r\n >>nosuch from film", "no such column: nosuch")]
        [InlineData("select * from>> ;", "incomplete input")]
        [InlineData("select * from nosuch", "no such table: nosuch")]
        public async Task An_error_is_marked_in_the_script(string marked, string words)
        {
            var script = marked.Replace(">>", "");
            StatementStarted? started = null;
            var error = await Assert.ThrowsAsync<SqliteFileException>(() => RunAsync(script, onStarted: statement => started = statement));

            var describer = new SqliteErrorDescriber();
            Assert.Equal(words, describer.Describe(error));
            var place = marked.IndexOf(">>", StringComparison.Ordinal);
            Assert.Equal(place < 0 ? null : place, describer.OffsetInScript(error, script, started!));
        }

        [Fact]
        public async Task A_plan_that_is_too_large_is_refused()
        {
            // Each level reads the one below it twice.
            var sql = "select * from film limit 1";
            for (var i = 0; i < 10; i++)
            {
                sql = $"select * from ({sql}) union all select * from ({sql})";
            }
            Assert.StartsWith("The plan has more than 5000 steps", await RefusedAsync(sql));

            Assert.Equal("The plan is larger than this server's limit of 1 KB per row (QueryExecution:MaxRowBytes).", await RefusedAsync("select * from film", maxRowBytes: 20));
            // Two names, each within the limit of a value.
            var name = new string('x', 600_000);
            Assert.Equal("The plan is larger than this server's limit of 977 KB per value (Sqlite:MaxValueBytes).",
                await RefusedAsync($"select 1 from film {name}, film {name}2"));
        }

        [Fact]
        public async Task A_text_over_the_limit_of_a_value_says_which_limit()
        {
            var error = await Assert.ThrowsAsync<SqliteFileException>(() => RunAsync($"select '{new string('x', 1_100_000)}'"));

            Assert.Contains("A value, or a row that is sorted or grouped, may have up to 977 KB in this statement: this server's Sqlite:MaxValueBytes", error.Message);
            Assert.Equal(DatabaseErrorKind.LimitReached, new SqliteErrorDescriber().Classify(error));
        }

        [Fact]
        public async Task A_stopped_plan_gives_its_place_back()
        {
            using var stop = new CancellationTokenSource();
            // Preparing it takes much longer than 50 ms, and nothing interrupts that: the stop is waiting when SQLite is ready.
            var sql = "select 1 as x";
            for (var i = 0; i < 17; i++)
            {
                sql = $"select x + x as x from ({sql})";
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(sql, ct: stop.Token, onStarted: _ => stop.CancelAfter(50)));

            // There is only one.
            Assert.Equal(["1<0: SCAN film"], await StepsAsync("select * from film"));
        }

        // On a connection that may write, with everything that the app lets through: a file that is only read would not show a change.
        [Theory]
        [InlineData("insert into film values (1, 'a', 1)")]
        [InlineData("delete from film")]
        [InlineData("with x as (select 5) replace into film select 5, 'x', 5")]
        [InlineData("update film set title = 'x' returning id")]
        public void Explaining_a_change_changes_nothing(string sql)
        {
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(connection, "insert into film values (7, 'seed', 1)");
            var before = raw.sqlite3_total_changes(connection.Handle);

            SqliteTestFiles.Run(connection, SqliteExplain.Prefix + sql);

            Assert.Equal(before, raw.sqlite3_total_changes(connection.Handle));
            Assert.Equal("7 seed", SqliteTestFiles.Run(connection, "select group_concat(id || ' ' || title) from film"));
        }
    }
}

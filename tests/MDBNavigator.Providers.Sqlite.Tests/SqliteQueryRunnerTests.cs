using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Diagnostics;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public sealed class SqliteQueryRunnerTests : IDisposable
    {
        private const string Endless = "with recursive r(x) as (select 1 union all select x + 1 from r) ";
        private const int MemoryLimit = 64 * 1024 * 1024;

        private readonly SqliteTestFiles _files = new();
        private readonly SqliteWorkPlaces _places = new(new SqliteOptions { MaxConcurrentQueries = 2, MaxValueBytes = 1_000_000, MaxMemoryBytes = MemoryLimit });

        public SqliteQueryRunnerTests()
        {
            _files.Create("a.db", "create table t(id integer primary key, d date, x); insert into t values (1, '2024-01-02', null), (2, 20240102, x'00ff');");
        }

        public void Dispose() => _files.Dispose();

        private sealed record Result(List<QueryStreamItem> Items, QueryStreamStats Stats, Exception? Error, TimeSpan Time, List<string> Notices)
        {
            public IEnumerable<QueryBatch> Batches => Items.OfType<QueryBatch>();
            public IEnumerable<StatementFinished> Finished => Items.OfType<StatementFinished>();
            public object?[][] Rows(int resultSet = 0) => Batches.Where(batch => batch.ResultSetIndex == resultSet).SelectMany(batch => batch.Rows).ToArray();
        }

        private async Task<Result> RunAsync(string script, CancellationToken ct = default, int? maxRows = null, int? maxRowBytes = null, int? timeout = null,
            Action<QueryStreamItem>? onItem = null, string database = "a.db")
        {
            var items = new List<QueryStreamItem>();
            var stats = new QueryStreamStats();
            var notices = new List<string>();
            var clock = Stopwatch.StartNew();
            Exception? error = null;
            try
            {
                await foreach (var item in new SqliteQueryRunner(_files.Open(), _places, database)
                    .StreamQuery(script, 2, timeout, maxRows, maxRowBytes, stats, notice => notices.Add(notice.Message), ct))
                {
                    items.Add(item);
                    onItem?.Invoke(item);
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            return new Result(items, stats, error, clock.Elapsed, notices);
        }

        [Fact]
        public async Task Each_statement_sends_its_start_its_rows_and_its_end()
        {
            var run = await RunAsync("select * from t;\ncreate temp table n(a); insert into n values (1), (2), (3); select a from n");
            Assert.Null(run.Error);
            Assert.Equal(["StatementStarted", "QueryBatch", "StatementFinished", "StatementStarted", "StatementFinished", "StatementStarted", "StatementFinished",
                "StatementStarted", "QueryBatch", "QueryBatch", "StatementFinished"], run.Items.Select(item => item.GetType().Name));
            Assert.Equal([[1L, "2024-01-02", null], [2L, 20240102L, "0x00FF"]], run.Rows());
            Assert.Equal(new ColumnInfo("d", DbTypeCategory.Number, "date"), run.Batches.First().Columns![1]);
            Assert.Equal(new ColumnInfo("x", DbTypeCategory.Binary, ""), run.Batches.First().Columns![2]);
            Assert.Equal([2L, 0L, 0L, 3L], run.Finished.Select(finished => finished.RowCount));
            Assert.Equal([1, 0, 0, 1], run.Finished.Select(finished => finished.ResultSetCount));
            Assert.Equal([-1, -1, 3, -1], run.Finished.Select(finished => finished.RecordsAffected));
            Assert.Equal((5L, 3, false), (run.Stats.RowCount, run.Stats.RecordsAffected, run.Stats.Truncated));
        }

        // Read-only connections can write to temporary tables: a statement that must not run would show there.
        [Fact]
        public async Task A_failed_statement_ends_the_script()
        {
            var run = await RunAsync("select 1; insert into nosuch values (1); select 2");
            Assert.Contains("no such table: nosuch", Assert.IsType<SqliteFileException>(run.Error).Message);
            Assert.Equal(2, run.Items.OfType<StatementStarted>().Count());
            Assert.Single(run.Finished);
        }

        // What the Messages tab says of a statement: its changed rows, or -1 for "Done". Temporary tables can be written in a read-only file.
        // Only the statement's own rows count, as SQLite counts them, not those that a trigger or a foreign key changes.
        [Theory]
        [InlineData("insert into n values (3, 0), (4, 0)", 2)]
        [InlineData("insert into n select 10, 0 union select 11, 0 union select 12, 0", 3)]
        [InlineData("with s(x) as (values (20), (21)) insert into n select x, 0 from s", 2)]
        [InlineData("replace into n values (1, 5)", 1)]
        [InlineData("insert or ignore into n values (1, 5)", 0)]
        [InlineData("insert into n values (1, 5) on conflict (a) do update set b = 5", 1)]
        [InlineData("update n set b = 1", 2)]
        [InlineData("update n set b = 1 where a = 99", 0)]
        [InlineData("update n set b = 1 returning a", 2)]
        [InlineData("/* c */ delete from n", 2)]
        [InlineData("create temp table m as select * from n", -1)]
        [InlineData("create temp table m(a)", -1)]
        [InlineData("drop table n", -1)]
        [InlineData("alter table n add column c", -1)]
        [InlineData("explain delete from n", -1)]
        [InlineData("with s as (select 1) select * from s", -1)]
        [InlineData("begin", -1)]
        [InlineData("pragma table_info(n)", -1)]
        public async Task A_statement_says_how_many_rows_it_changed(string sql, int changed)
        {
            var run = await RunAsync("create temp table n(a primary key, b); create temp table log(x); insert into n values (1, 0), (2, 0); "
                + "create temp trigger r after insert on n begin insert into log values (1); insert into log values (2); end; " + sql);
            Assert.Null(run.Error);
            Assert.Equal(changed, run.Finished.Last().RecordsAffected);
        }

        [Fact]
        public async Task A_refused_change_says_nothing_about_rows()
        {
            var run = await RunAsync("insert into t values (3, null, null), (4, null, null)");
            Assert.Contains("readonly", Assert.IsType<SqliteFileException>(run.Error).Message);
            Assert.Empty(run.Finished);
            Assert.Equal(-1, run.Stats.RecordsAffected);
        }

        // The driver loses such an error when the reader is closed early.
        [Fact]
        public async Task An_error_in_a_later_row_is_not_lost()
        {
            var run = await RunAsync("select abs(v) from (select 1 v union all select 2 union all select -9223372036854775807 - 1)");
            Assert.Contains("integer overflow", run.Error!.Message);
        }

        [Fact]
        public async Task At_the_row_limit_a_result_ends_and_the_script_goes_on()
        {
            var run = await RunAsync(Endless + "select x from r; create temp table n(a); insert into n values (1), (2), (3), (4); update n set a = a + 10 returning a; select sum(a) from n; select 1 union all select 2 union all select 3", maxRows: 3);
            Assert.Null(run.Error);
            Assert.Equal([3, 3, 1, 3], run.Batches.GroupBy(batch => batch.ResultSetIndex).Select(set => set.Sum(batch => batch.Rows.Count)));
            Assert.Equal([true, true, false, false], run.Batches.Where(batch => batch.IsLastBatch).Select(batch => batch.Truncated));
            // All four rows were changed, although only three were read.
            Assert.Equal([[50L]], run.Rows(2));
            Assert.Equal(4, run.Finished.ElementAt(3).RecordsAffected);
        }

        [Theory]
        [InlineData("select count(*) from r")]
        [InlineData("select x from r")]
        [InlineData("select x from r where x < 0")]
        [InlineData("select count(*) from r a, r b")]
        public async Task Stop_ends_an_endless_query_and_the_rest_does_not_run(string query)
        {
            using var stop = new CancellationTokenSource();
            var run = await RunAsync(Endless + query + "; select 'next'", stop.Token, onItem: item =>
            {
                if (item is StatementStarted) stop.CancelAfter(100);
            });
            // A run that doesn't stop within 10 seconds ends with another exception.
            Assert.IsAssignableFrom<OperationCanceledException>(run.Error);
            Assert.Single(run.Items.OfType<StatementStarted>());
        }

        // At any moment: before the file is open, between two statements, at the very end. Each run ends, and gives its place back.
        [Fact]
        public async Task Stop_at_any_moment_is_safe()
        {
            var random = new Random(1);
            await Parallel.ForEachAsync(Enumerable.Range(0, 400), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (_, _) =>
            {
                int delay;
                lock (random)
                {
                    delay = random.Next(0, 25);
                }
                using var stop = new CancellationTokenSource(delay);
                var run = await RunAsync("select 1; select 2; " + Endless + "select count(*) from (select x from r limit 20000); select 3", stop.Token);
                Assert.True(run.Error is null or OperationCanceledException, run.Error?.ToString());
            });
            Assert.Null((await RunAsync("select 1")).Error);
            GC.Collect();
        }

        // This one GLOB takes some seconds, and nothing can interrupt it. The run ends without it, but its place isn't free before the
        // call is over. With more memory than the default, so the value limit stays at its setting and the text can be this long.
        [Fact]
        public async Task A_run_inside_one_long_call_is_given_up_and_keeps_its_place()
        {
            var places = new SqliteWorkPlaces(new SqliteOptions { MaxConcurrentQueries = 1, MaxMemoryBytes = 1L << 30 }) { GiveUpAfter = TimeSpan.FromMilliseconds(100) };
            using var stop = new CancellationTokenSource();
            var before = raw.sqlite3_memory_used();
            var run = DrainAsync("select printf('%.*c', 9900000, 'a') glob '*[' || printf('%.*c', 240, 'b') || ']'", stop.Token);
            // The long text is there, and SQLite goes from it straight into GLOB. A Stop before that would end the run in the ordinary way.
            while (!run.IsCompleted && raw.sqlite3_memory_used() < before + 9_000_000)
            {
                await Task.Delay(5);
            }
            stop.Cancel();
            var error = await Assert.ThrowsAsync<ChangesKeptException>(() => run);
            Assert.Equal(SqliteWork.GaveUp, error.Message);

            var waited = false;
            await places.EnterAsync(() => waited = true, CancellationToken.None);
            Assert.True(waited);
            places.Leave();

            async Task DrainAsync(string script, CancellationToken ct)
            {
                await foreach (var _ in new SqliteQueryRunner(_files.Open(), places, "a.db").StreamQuery(script, 2, ct: ct))
                {
                }
            }
        }

        // Nobody reads the result any more, and nobody cancelled.
        [Fact]
        public async Task A_reader_that_goes_away_ends_the_run()
        {
            for (var i = 0; i < 3; i++)
            {
                await foreach (var item in new SqliteQueryRunner(_files.Open(), _places, "a.db").StreamQuery(Endless + "select x from r", 100))
                {
                    if (item is QueryBatch)
                    {
                        break;
                    }
                }
            }
            Assert.Null((await RunAsync("select 1")).Error);
        }

        [Fact]
        public async Task The_statement_timeout_is_told_apart_from_Stop()
        {
            var run = await RunAsync(Endless + "select count(*) from r", timeout: 1);
            Assert.Contains("CommandTimeoutSeconds", Assert.IsType<SqliteFileException>(run.Error).Message);
            Assert.True(run.Time.TotalSeconds > 0.9);
        }

        // Each of these would take gigabytes. The first four grow from row to row; the others are over before the next row, where
        // SQLite asks nobody.
        [Theory]
        [InlineData(7, "select x from r order by zeroblob(1000) || x")]
        [InlineData(7, "select count(*) from (select distinct zeroblob(1000) || x from r)")]
        [InlineData(7, "select x, group_concat(zeroblob(1000) || x) over (order by x) from r")]
        [InlineData(7, "select x from r order by zeroblob(900000) || x")]
        [InlineData(18, "select {0}", "zeroblob(900000) || #")]
        [InlineData(18, "select {0}", "randomblob(900000)")]
        [InlineData(18, "select 1 where 5 in ({0})", "zeroblob(900000) || #")]
        [InlineData(18, "select {0} from r", "group_concat(zeroblob(900000) || x)")]
        [InlineData(18, "select max({0})", "length(printf('%.*c', 900000, #))", 900)]
        public async Task A_query_can_not_take_more_memory_than_allowed(int code, string query, string item = "", int count = 1900)
        {
            var peak = 0L;
            using var over = new CancellationTokenSource();
            var watch = Task.Run(async () =>
            {
                while (!over.IsCancellationRequested)
                {
                    peak = Math.Max(peak, raw.sqlite3_memory_used());
                    await Task.Delay(1);
                }
            });
            var run = await RunAsync(Endless + string.Format(null, query, string.Join(',', Enumerable.Range(0, count).Select(i => item.Replace("#", $"{i}")))));
            over.Cancel();
            await watch;
            var error = Assert.IsType<SqliteFileException>(run.Error);
            // 7: stopped at the memory limit. 18: the lowered limit of a value refused it before.
            Assert.Equal(code, error.SqliteErrorCode);
            Assert.Contains("Sqlite:MaxMemoryBytes", error.Message);
            Assert.InRange(peak, 0, 3L * MemoryLimit);
        }

        // The limits are for what is too much: an ordinary result with many columns passes, although its values get a lower limit.
        [Fact]
        public async Task A_wide_result_of_ordinary_values_passes()
        {
            var columns = string.Join(',', Enumerable.Range(0, 500).Select(i => $"c{i}"));
            _files.Create("wide.db", $"create table w({columns}); insert into w(c0, c499) values ('a', 'b'), ('c', 'd');");
            var run = await RunAsync("select * from w; select * from w order by c0", database: "wide.db");
            Assert.Null(run.Error);
            Assert.Equal((500, "b"), (run.Rows()[0].Length, run.Rows()[0][499]));
            Assert.Equal(2, run.Rows(1).Length);
        }

        // While SQLite has no memory, a file can't be looked at, so the list can't say that it belongs in it.
        [Fact]
        public void Without_memory_the_list_is_an_error_and_not_a_yes()
        {
            raw.sqlite3_hard_heap_limit64(raw.sqlite3_memory_used() + 1000);
            try
            {
                var error = Assert.Throws<SqliteFileException>(() => _files.Open().Databases());
                Assert.Equal(raw.SQLITE_NOMEM, error.SqliteErrorCode);
                Assert.Contains("Sqlite:MaxMemoryBytes", error.Message);
            }
            finally
            {
                raw.sqlite3_hard_heap_limit64(0);
                raw.sqlite3_soft_heap_limit64(0);
            }
        }

        // Prepared, not run: each level doubles the one below, and SQLite asks nobody. The last lock ends it. Also through views.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_statement_that_is_too_large_to_prepare_ends_too(bool views)
        {
            var script = views
                ? "create temp view v0 as select id as x from t;" + string.Concat(Enumerable.Range(1, 26).Select(i => $"create temp view v{i} as select x + x as x from v{i - 1};")) + "select * from v26"
                : string.Concat(Enumerable.Repeat("select x + x as x from (", 26)) + "select id as x from t" + new string(')', 26);
            raw.sqlite3_memory_highwater(1);
            var run = await RunAsync(script);
            Assert.Contains("Sqlite:MaxMemoryBytes", Assert.IsType<SqliteFileException>(run.Error).Message);
            Assert.InRange(raw.sqlite3_memory_highwater(0), MemoryLimit, 3L * MemoryLimit);
            // Taken away when nothing works any more: the app's own database uses the same library.
            Assert.Equal(0, raw.sqlite3_hard_heap_limit64(-1));
            // And SQLite's note that memory is nearly full is gone: a plain connection, as the app's own, fills its page cache again.
            Assert.InRange(PageCacheAfterScan(), 1_000_000, long.MaxValue);
            Assert.Null((await RunAsync("select * from t")).Error);
        }

        // A table whose column is worked out from the one before twice, 24 times over. SQLite would make a program of 100 million steps of it.
        [Fact]
        public async Task A_statement_of_too_many_steps_is_refused_and_a_large_honest_one_runs()
        {
            _files.Create("steps.db", $"create table g (x); {SqliteCompletionTests.DoublingColumns("g", "last", 24)}");
            raw.sqlite3_memory_highwater(1);
            var run = await RunAsync("select last from g", database: "steps.db");
            Assert.Equal(SqliteWork.StatementTooLarge, Assert.IsType<SqliteFileException>(run.Error).Message);
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 60_000_000);

            // 1.1 million steps.
            var row = $"({string.Join(',', Enumerable.Repeat("'abc'", 10))})";
            run = await RunAsync($"create temp table i(a,b,c,d,e,f,g,h,i,j); insert into i values {string.Join(',', Enumerable.Repeat(row, 100_000))}; select count(*) from i");
            Assert.Null(run.Error);
            Assert.Equal(100_000L, run.Rows()[0][0]);
        }

        private long PageCacheAfterScan()
        {
            _files.Create("plain.db", "create table p(x); insert into p with recursive r(i) as (select 1 union all select i + 1 from r limit 3000) select zeroblob(1000) from r;");
            using var connection = SqliteTestFiles.Connect(_files["plain.db"]);
            SqliteTestFiles.Run(connection, "select sum(length(x)) from p");
            Assert.Equal(raw.SQLITE_OK, raw.sqlite3_db_status(connection.Handle!, raw.SQLITE_DBSTATUS_CACHE_USED, out var used, out _, 0));
            return used;
        }

        [Fact]
        public async Task A_temporary_table_is_limited_too_and_ends_with_the_run()
        {
            var run = await RunAsync("create temp table n(a); insert into n " + Endless + "select hex(randomblob(500)) from r; select 1");
            Assert.Contains("Sqlite:MaxMemoryBytes", run.Error!.Message);
            Assert.Contains("no such table", (await RunAsync("select * from n")).Error!.Message);
        }

        // Two at once: the small one isn't stopped for the big one, which started later.
        [Fact]
        public async Task The_query_that_needs_the_memory_is_the_one_that_stops()
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var small = RunAsync(Endless + "select count(*) from (select x from r limit 15000000)", onItem: _ => started.TrySetResult());
            await started.Task;
            var big = await RunAsync(Endless + "select x from r order by zeroblob(1000) || x");
            Assert.Contains("Sqlite:MaxMemoryBytes", big.Error!.Message);
            Assert.Null((await small).Error);
        }

        [Fact]
        public async Task A_run_without_a_free_place_waits_and_says_so()
        {
            using var stop = new CancellationTokenSource();
            // A place is taken before the first await that waits, so these two have both when RunAsync comes back.
            var first = RunAsync(Endless + "select count(*) from r", stop.Token);
            var second = RunAsync(Endless + "select count(*) from r", stop.Token);
            var third = RunAsync("select 1");
            using var impatient = new CancellationTokenSource();
            var fourth = RunAsync("select 1", impatient.Token);
            // Two run and two wait: that is all.
            var refused = await RunAsync("select 1");
            Assert.Equal("This server is busy with SQLite queries: 2 of them may run and 2 more may wait (Sqlite:MaxConcurrentQueries). Try again in a moment.",
                Assert.IsType<SqliteNoPlaceException>(refused.Error).Message);
            Assert.Empty(refused.Notices);
            impatient.Cancel();
            Assert.IsAssignableFrom<OperationCanceledException>((await fourth).Error);
            Assert.False(third.IsCompleted);
            stop.Cancel();
            Assert.Null((await third).Error);
            Assert.Equal(["Waiting for a free place: the limit of SQLite queries at once on this server is 2 (Sqlite:MaxConcurrentQueries)."], (await third).Notices);
            Assert.Empty((await first).Notices);
            await second;
        }

        [Fact]
        public async Task A_value_over_the_limit_is_refused_and_a_large_one_is_cut()
        {
            Assert.Contains("Sqlite:MaxValueBytes", (await RunAsync("select zeroblob(1000001)")).Error!.Message);

            // Without MaxRowBytes a row still shows no more than one value may have.
            var row = (await RunAsync("select zeroblob(600000), zeroblob(600000)")).Rows()[0];
            Assert.Equal((2 + 2 * 600000, "[too large to show: 586 KB]"), (((string)row[0]!).Length, row[1]));

            var run = await RunAsync("select printf('%.*c', 500000, 'a'), zeroblob(500000), 7, null, printf('%.*c', 1000, 'b')", maxRowBytes: 65536);
            Assert.Equal([new string('a', 1000) + "… [cut: 489 KB in total]", "[too large to show: 489 KB]", 7L, null, new string('b', 1000)], run.Rows()[0]);
        }

        [Fact]
        public async Task Texts_keep_a_zero_character_and_show_bytes_that_are_no_text()
        {
            _files.Create("16.db", "pragma encoding = 'UTF-16le'; create table t(x); insert into t values ('é😀');");
            Assert.Equal("é😀", (await RunAsync("select x from t", database: "16.db")).Rows()[0][0]);
            Assert.Equal(["a\0b", "a\ufffdb"], (await RunAsync("select cast(x'610062' as text), cast(x'61ff62' as text)")).Rows()[0]);
        }

        [Theory]
        [InlineData("begin; create temp table n(a); savepoint s; insert into n values (1); rollback to s; select count(*) from n; commit", null)]
        [InlineData("begin; select 1", null)]
        [InlineData("insert into t(d) values (1)", "attempt to write a readonly database")]
        [InlineData("create table n(a)", "attempt to write a readonly database")]
        [InlineData("begin; delete from t", "attempt to write a readonly database")]
        [InlineData("attach 'x.db' as x", "not authorized")]
        [InlineData("select 1; attach 'x.db' as x", "not authorized")]
        [InlineData("vacuum into 'x.db'", "authorization denied")]
        [InlineData("vacuum", "authorization denied")]
        [InlineData("pragma temp_store = file", "not authorized")]
        [InlineData("pragma temp_store_directory = 'x'", "not authorized")]
        [InlineData("select load_extension('x')", "not authorized")]
        [InlineData("create virtual table temp.f using fts5(a)", "not authorized")]
        [InlineData("create virtual table temp.g using geopoly(a)", "not authorized")]
        public async Task The_file_stays_as_it_is(string script, string? error)
        {
            var before = File.GetLastWriteTimeUtc(_files["a.db"]);
            var run = await RunAsync(script);
            if (error is null) Assert.Null(run.Error); else Assert.Contains(error, run.Error!.Message);
            Assert.Equal(["a.db"], _files.Names);
            Assert.Equal(before, File.GetLastWriteTimeUtc(_files["a.db"]));
            // Nothing holds the file after the run.
            _files.Create("a.db", "insert into t(d) values (3);");
        }

        // Made by the administrator: only making a new one is refused.
        [Fact]
        public async Task A_full_text_table_in_the_file_can_be_searched()
        {
            _files.Create("f.db", "create virtual table f using fts5(a); insert into f values ('one two'), ('three');");
            Assert.Equal([["one two"]], (await RunAsync("select a from f where f match 'two'", database: "f.db")).Rows());
        }

        [Fact]
        public async Task A_long_error_message_is_cut()
        {
            var message = (await RunAsync("select * from t, " + new string('n', 500_000))).Error!.Message;
            Assert.StartsWith("no such table: nnn", message);
            Assert.InRange(message.Length, 1500, 2100);
            Assert.EndsWith("nnn", message);
        }

        // SQLite recurses for nested expressions, views and compound selects: at its own limits the thread's stack must hold.
        [Fact]
        public async Task Deeply_nested_sql_is_an_answer_or_an_error_and_no_crash()
        {
            Assert.Null((await RunAsync("select " + string.Concat(Enumerable.Repeat("1+", 900)) + "1")).Error);
            await RunAsync("select " + new string('(', 5000) + "1" + new string(')', 5000));
            await RunAsync("select " + string.Concat(Enumerable.Repeat("(select ", 900)) + "1" + new string(')', 900));
            await RunAsync(string.Join(" union all ", Enumerable.Repeat("select 1", 500)));
            await RunAsync("with a0 as (select 1 x)" + string.Concat(Enumerable.Range(1, 900).Select(i => $", a{i} as (select x from a{i - 1})")) + " select * from a900");
            await RunAsync("select json('" + new string('[', 5000) + new string(']', 5000) + "')");
            Assert.Null((await RunAsync("select 1")).Error);
        }

        private const string Wal = "pragma journal_mode = wal; create table t(x, y); insert into t with recursive r(x) as (select 1 union all select x + 1 from r where x < 20000) select x, printf('%.200c', 'a') from r;";

        // Nobody has the file open, so it is read as one that doesn't change. Then its program opens it, changes it and moves the change
        // into the file while the query runs.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_file_that_changed_during_the_run_is_an_error(bool staysOpen)
        {
            _files.Create("w.db", Wal);
            SqliteConnection? other = null;
            var run = await RunAsync("select x, y from t; select 'next'", database: "w.db", onItem: item =>
            {
                if (item is QueryBatch { BatchIndex: 0, ResultSetIndex: 0 })
                {
                    other = SqliteTestFiles.Connect(_files["w.db"]);
                    SqliteTestFiles.Run(other, "update t set y = printf('%.200c', 'b');");
                    SqliteTestFiles.Run(other, "pragma wal_checkpoint(truncate);");
                    if (!staysOpen) other.Dispose();
                }
            });
            other?.Dispose();
            Assert.IsType<SqliteFileChangedException>(run.Error);
            Assert.DoesNotContain(run.Batches, batch => batch.ResultSetIndex == 1);
        }

        // The change is in the -wal file, which this run doesn't read: the result is the file as it was at the start.
        [Fact]
        public async Task A_change_that_is_not_in_the_file_yet_is_no_error()
        {
            _files.Create("w.db", Wal);
            SqliteConnection? other = null;
            var run = await RunAsync("select distinct y from t", database: "w.db", onItem: item =>
            {
                if (item is StatementStarted)
                {
                    other = SqliteTestFiles.Connect(_files["w.db"]);
                    SqliteTestFiles.Run(other, "pragma wal_autocheckpoint = 0;");
                    SqliteTestFiles.Run(other, "update t set y = 'b';");
                }
            });
            Assert.Null(run.Error);
            other!.Dispose();
            Assert.Equal("b", Assert.Single((await RunAsync("select distinct y from t", database: "w.db")).Rows())[0]);
        }
    }
}

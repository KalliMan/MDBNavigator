using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Diagnostics;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Scripts where the users may change the files (Sqlite:AllowWrites).
    public sealed class SqliteWritingRunTests : IDisposable
    {
        private const string Endless = "with recursive r(x) as (select 1 union all select x + 1 from r) ";

        private readonly SqliteTestFiles _files = new();
        private readonly SqliteErrorDescriber _describer = new(allowWrites: true);

        public SqliteWritingRunTests()
        {
            _files.Create("a.db", "create table t(id integer primary key, x); create table child(t int references t(id) deferrable initially deferred);");
        }

        public void Dispose() => _files.Dispose();

        private static SqliteWorkPlaces Places(long minFree = 0, TimeSpan? giveUpAfter = null, TimeSpan? waitForLocks = null)
            => new(new SqliteOptions { AllowWrites = true, MaxValueBytes = 100_000_000 })
            {
                MinFreeDiskBytes = _ => minFree,
                GiveUpAfter = giveUpAfter ?? TimeSpan.FromSeconds(10),
                WaitForLocks = waitForLocks ?? TimeSpan.FromSeconds(5)
            };

        private async Task<(List<QueryStreamItem> Items, Exception? Error)> RunAsync(string script, SqliteWorkPlaces? places = null, int? maxRows = null,
            Action<QueryStreamItem>? onItem = null, CancellationToken ct = default, int batchSize = 2)
        {
            var items = new List<QueryStreamItem>();
            try
            {
                await foreach (var item in new SqliteQueryRunner(_files.Open(allowWrites: true), places ?? Places(), "a.db").StreamQuery(script, batchSize, null, maxRows, ct: ct))
                {
                    items.Add(item);
                    onItem?.Invoke(item);
                }
            }
            catch (Exception ex)
            {
                return (items, ex);
            }
            return (items, null);
        }

        private object? Value(string sql)
        {
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            return SqliteTestFiles.Run(connection, sql);
        }

        [Fact]
        public async Task Each_statement_commits_on_its_own()
        {
            var (items, error) = await RunAsync("insert into t(x) values ('a'), ('b'); insert into nosuch values (1); insert into t(x) values ('c')");
            Assert.Contains("no such table: nosuch", error!.Message);
            Assert.Equal(2, Assert.Single(items.OfType<StatementFinished>()).RecordsAffected);
            Assert.Equal(2L, Value("select count(*) from t"));
        }

        [Theory]
        [InlineData("begin; insert into t(x) values (1)", 0)]
        [InlineData("begin; insert into t(x) values (1); insert into nosuch values (1); commit", 0)]
        [InlineData("begin; insert into t(x) values (1); commit; begin; insert into t(x) values (2)", 1)]
        public async Task A_transaction_still_open_at_the_end_is_undone(string script, long rows)
        {
            await RunAsync(script);
            Assert.Equal(rows, Value("select count(*) from t"));
            Assert.Equal(["a.db"], _files.Names);
        }

        // With a row limit the statement isn't read to its end, and SQLite commits only when it is closed.
        [Fact]
        public async Task The_answer_to_the_closing_of_a_statement_counts()
        {
            var (items, error) = await RunAsync("insert into t(x) values (1), (2), (3) returning id", maxRows: 1);
            Assert.Null(error);
            Assert.Equal(3, items.OfType<StatementFinished>().Single().RecordsAffected);
            Assert.True(items.OfType<QueryBatch>().Last().Truncated);
            Assert.Equal(3L, Value("select count(*) from t"));

            (items, error) = await RunAsync("insert into child values (77), (78), (79) returning t", maxRows: 1);
            Assert.Equal("Error 787: FOREIGN KEY constraint failed", Assert.IsType<SqliteFileException>(error).Message);
            Assert.Empty(items.OfType<StatementFinished>());
            Assert.Equal(0L, Value("select count(*) from child"));
        }

        [Fact]
        public async Task What_Stop_ends_is_not_saved()
        {
            // The second statement never ends by itself, so Stop always comes while it runs or before.
            using var stop = new CancellationTokenSource();
            var (_, error) = await RunAsync("insert into t(x) values (0);" + Endless + "insert into t(x) select x from r", onItem: item =>
            {
                if (item is StatementFinished)
                {
                    stop.CancelAfter(100);
                }
            }, ct: stop.Token);
            Assert.True(_describer.IsCancellation(error!), error!.ToString());
            Assert.Equal(1L, Value("select count(*) from t"));

            // While its rows are on their way: every change is made by then, and only the commit is missing.
            using var second = new CancellationTokenSource();
            (_, error) = await RunAsync("insert into t(x) values (1), (2), (3), (4), (5), (6), (7), (8), (9) returning id", onItem: item =>
            {
                if (item is QueryBatch)
                {
                    second.Cancel();
                }
            }, ct: second.Token);
            Assert.True(_describer.IsCancellation(error!));
            Assert.Equal(1L, Value("select count(*) from t"));
            Assert.Equal(["a.db"], _files.Names);
        }

        // Stop comes when SQLite has saved the change and the browser hasn't heard of it: from the channel, and with the channel full.
        [Theory]
        [InlineData("insert into t(x) values (1), (2)", 0)]
        [InlineData("insert into t(x) values (1), (2) returning id", 1)]
        [InlineData("begin; insert into t(x) values (1), (2); commit; select 1", 0)]
        public async Task What_was_saved_before_Stop_is_reported(string script, int batches)
        {
            using var stop = new CancellationTokenSource();
            var starts = 0;
            var (items, error) = await RunAsync(script, onItem: item =>
            {
                if (item is StatementStarted started && ++starts == Math.Max(1, started.StatementCount - 1))
                {
                    // The statement goes on while this waits.
                    Assert.True(SpinWait.SpinUntil(() => (long)Value("select count(*) from t")! == 2, TimeSpan.FromSeconds(30)));
                    Thread.Sleep(50);
                    stop.Cancel();
                }
            }, ct: stop.Token);
            Assert.True(_describer.IsCancellation(error!), error!.ToString());
            var last = Assert.IsType<StatementFinished>(items[^1]);
            Assert.Equal((starts - 1, true), (last.StatementIndex, last.IsAfterStop));
            Assert.Equal(batches, items.OfType<QueryBatch>().Count());
            Assert.Equal(2L, Value("select count(*) from t"));
        }

        // The last rows are still waiting for the browser then, and nothing more comes after them.
        [Theory]
        [InlineData(5, 2)]
        [InlineData(250, 100)]
        public async Task What_was_saved_before_Stop_is_reported_with_its_last_rows(int rows, int batchSize)
        {
            using var stop = new CancellationTokenSource();
            var values = string.Join(',', Enumerable.Range(0, rows).Select(i => $"({i})"));
            var (items, error) = await RunAsync($"insert into t(x) values {values} returning id", onItem: item =>
            {
                if (item is QueryBatch { IsFirstBatch: true })
                {
                    Assert.True(SpinWait.SpinUntil(() => (long)Value("select count(*) from t")! == rows, TimeSpan.FromSeconds(30)));
                    stop.Cancel();
                }
            }, ct: stop.Token, batchSize: batchSize);
            Assert.True(_describer.IsCancellation(error!), error!.ToString());
            var last = Assert.IsType<StatementFinished>(items[^1]);
            Assert.Equal((true, (long)rows, rows), (last.IsAfterStop, last.RowCount, last.RecordsAffected));
            Assert.Equal(rows, items.OfType<QueryBatch>().Sum(batch => batch.Rows.Count));
            Assert.True(items.OfType<QueryBatch>().Last().IsLastBatch);
        }

        // A result that is cut is saved only when it is closed, so Stop comes in time while its last rows wait.
        [Fact]
        public async Task A_cut_result_is_not_saved_after_Stop()
        {
            using var stop = new CancellationTokenSource();
            var (items, error) = await RunAsync("insert into t(x) values (1), (2), (3), (4), (5), (6), (7), (8), (9) returning id", maxRows: 5, onItem: item =>
            {
                if (item is QueryBatch)
                {
                    stop.Cancel();
                }
            }, ct: stop.Token);
            Assert.True(_describer.IsCancellation(error!), error!.ToString());
            Assert.Empty(items.OfType<StatementFinished>());
            Assert.Equal(0L, Value("select count(*) from t"));
        }

        // A disk that doesn't answer, or fails, when SQLite has begun to save.
        [Fact]
        public async Task When_nobody_knows_whether_it_was_saved_the_message_says_so()
        {
            using var answers = new ManualResetEventSlim();
            using var saving = new ManualResetEventSlim();
            Task<SqliteWork> StartAsync(Action<SqliteWork, sqlite3_stmt> atTheEnd) => SqliteWork.StartAsync(Places(giveUpAfter: TimeSpan.FromMilliseconds(100)), _files.Open(allowWrites: true), "a.db", write: true, work =>
            {
                using var prepared = work.Prepare("insert into t(x) values (1)"u8, 0, out _);
                work.SetWrites(prepared);
                work.Must(raw.sqlite3_step(prepared));
                atTheEnd(work, prepared);
            }, null, default);

            var work = await StartAsync((_, _) =>
            {
                saving.Set();
                answers.Wait();
            });
            saving.Wait();
            Assert.Equal(SqliteWork.GaveUpSaving, (await Assert.ThrowsAsync<ChangesKeptException>(work.EndAsync)).Message);
            answers.Set();
            await work.Done;

            work = await StartAsync((work, _) => work.Must(raw.SQLITE_IOERR));
            await Assert.ThrowsAsync<SqliteFileException>(() => work.Done);
            var kept = await Assert.ThrowsAsync<ChangesKeptException>(work.EndAsync);
            Assert.Equal((SqliteWork.SavingFailed, raw.SQLITE_IOERR), (kept.Message, ((SqliteFileException)kept.InnerException!).SqliteErrorCode));
        }

        // As SqliteQueryRunnerTests.A_run_inside_one_long_call: Stop comes while nothing can interrupt the statement. It ends by itself seconds later.
        [Fact]
        public async Task A_run_that_is_given_up_saves_nothing_when_it_ends()
        {
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true, MaxConcurrentQueries = 1 }) { GiveUpAfter = TimeSpan.FromMilliseconds(100), MinFreeDiskBytes = _ => 0 };
            using var stop = new CancellationTokenSource();
            var before = raw.sqlite3_memory_used();
            var run = RunAsync("insert into t(x) values (1); insert into t(x) select printf('%.*c', 6000000, 'a') glob '*[' || printf('%.*c', 240, 'b') || ']'", places, ct: stop.Token);
            while (!run.IsCompleted && raw.sqlite3_memory_used() < before + 5_500_000)
            {
                await Task.Delay(5);
            }
            stop.Cancel();
            Assert.Equal(SqliteWork.GaveUp + SqliteWork.GaveUpWriting, Assert.IsType<ChangesKeptException>((await run).Error).Message);
            // Free when the call is over and the file is closed.
            await places.EnterAsync(null, CancellationToken.None);
            Assert.Equal(1L, Value("select count(*) from t"));
            Assert.Equal(["a.db"], _files.Names);
        }

        [Fact]
        public async Task One_writes_at_a_time_and_others_wait_five_seconds()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin immediate; insert into t(x) values (1)");
            var clock = Stopwatch.StartNew();
            var (_, error) = await RunAsync("insert into t(x) values (2)");
            Assert.InRange(clock.Elapsed.TotalSeconds, 4.5, 9);
            Assert.Equal("Error 5: database is locked" + SqliteErrorDescriber.LockedForWritingHint, _describer.Describe(error!));

            var waiting = RunAsync("insert into t(x) values (3)");
            await Task.Delay(500);
            SqliteTestFiles.Run(other, "commit");
            Assert.Null((await waiting).Error);
            Assert.Equal(2L, Value("select count(*) from t"));
        }

        // 30 MB in one transaction, far more than SQLite's cache holds, while another program reads. SQLite can't write them into the file yet, and
        // would wait 5 seconds for it at each statement.
        [Fact]
        public async Task A_program_that_reads_delays_only_the_end_of_a_transaction()
        {
            const int inserts = 300;
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from t");
            using var tooLong = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Task? release = null;
            var (items, error) = await RunAsync("begin;" + string.Concat(Enumerable.Repeat("insert into t(x) values (randomblob(100000));", inserts)) + "commit", onItem: item =>
            {
                if (item is StatementFinished { StatementIndex: inserts })
                {
                    // The COMMIT waits for it.
                    release = Task.Delay(1000).ContinueWith(_ => SqliteTestFiles.Run(other, "commit"), TaskScheduler.Default);
                }
            }, ct: tooLong.Token);
            Assert.Null(error);
            await release!;
            Assert.Equal(inserts + 2, items.OfType<StatementFinished>().Count());
            Assert.Equal((long)inserts, Value("select count(*) from t"));
        }

        // SQLite runs many statements of its own for these, or the script has many ends that end nothing. Each would wait the whole time: minutes, with
        // the half second of this test. The reader never leaves, so the end is always the same.
        [Theory]
        [InlineData(Words + "insert into words select w from r")]
        [InlineData("begin;" + Words + "insert into words select w from r; commit")]
        [InlineData("savepoint a;" + Words + "insert into notes select w from r; release a")]
        [InlineData("many savepoints")]
        public async Task Beside_a_reader_all_calls_share_one_wait(string script)
        {
            if (script == "many savepoints")
            {
                script = "begin;" + string.Concat(Enumerable.Repeat("savepoint a; insert into t(x) values (randomblob(100000)); release a;", 300)) + "commit";
            }
            _files.Create("a.db", "create virtual table words using fts5(w); create table notes(w); "
                + "create trigger tr after insert on notes begin insert into words values (new.w); end");
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from t");
            using var tooLong = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var (_, error) = await RunAsync(script, Places(waitForLocks: TimeSpan.FromMilliseconds(500)), ct: tooLong.Token);
            Assert.Equal("Error 5: database is locked", Assert.IsType<SqliteFileException>(error).Message);
        }

        // The transaction uses its wait up: it is larger than SQLite's cache, and the reader is still there.
        [Fact]
        public async Task The_next_statement_waits_anew()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from t");
            Task? release = null;
            var (_, error) = await RunAsync(Endless + "select x from r limit 1; begin;" + string.Concat(Enumerable.Repeat("insert into t(x) values (randomblob(1000000));", 30))
                + "rollback; insert into t(x) values (2)", Places(waitForLocks: TimeSpan.FromSeconds(3)), onItem: item =>
            {
                if (item is StatementFinished { StatementIndex: 32 })
                {
                    release = Task.Delay(300).ContinueWith(_ => SqliteTestFiles.Run(other, "commit"), TaskScheduler.Default);
                }
            });
            Assert.Null(error);
            await release!;
            Assert.Equal(1L, Value("select count(*) from t"));
        }

        private const string Words = "with recursive r(x, w) as (select 1, 'w1' union all select x + 1, 'w' || (x * 7919 % 60000) || ' and ' || x from r where x < 60000) ";

        // The wait would take a minute, and nothing but the app's own handler ends it before.
        [Theory]
        [InlineData("begin immediate", "insert into t(x) values (1)")]
        [InlineData("begin; select * from t", "insert into t(x) values (1)")]
        [InlineData("begin; select * from t", "begin; insert into t(x) values (1); commit")]
        public async Task Stop_ends_the_wait_for_a_lock(string others, string script)
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, others);
            var work = await SqliteWork.StartAsync(Places(waitForLocks: TimeSpan.FromMinutes(1)), _files.Open(allowWrites: true), "a.db", write: true, work =>
            {
                foreach (var statement in script.Split(';'))
                {
                    work.Execute(statement);
                }
            }, null, default);
            await Task.Delay(500);
            Assert.False(work.Done.IsCompleted);
            // ChangesKeptException if the work isn't over 10 seconds after it.
            await work.EndAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work.Done);
            SqliteTestFiles.Run(other, "commit");
            Assert.Equal(0L, Value("select count(*) from t"));
        }

        // Before a transaction has the lock, and after it, a statement waits for others as before.
        [Theory]
        [InlineData("select 1")]
        [InlineData("begin")]
        [InlineData("begin; create temp table n(x); insert into n values (1)")]
        [InlineData("begin; explain insert into t(x) values (1); create temp table n(x)")]
        [InlineData("begin; insert into t(x) values (1); commit")]
        [InlineData("begin immediate; insert into t(x) values (1); end")]
        [InlineData("begin; insert into t(x) values (1); rollback")]
        [InlineData("savepoint a; insert into t(x) values (1); release a")]
        [InlineData("savepoint a; insert into t(x) values (1); rollback to a; release a")]
        [InlineData("begin", "create table n(x)")]
        [InlineData("begin; create table n(x); rollback; begin", "alter table t rename to u")]
        public async Task A_statement_waits_for_the_write_lock(string before, string last = "insert into t(x) values (2)")
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            Task? release = null;
            // The SELECT reads no file and is longer than what is sent ahead, so the last statement can't run before its rows are read.
            var (_, error) = await RunAsync($"{before}; {Endless} select x from r limit 20; {last}", onItem: item =>
            {
                if (release is null && item is QueryBatch { IsLastBatch: false })
                {
                    SqliteTestFiles.Run(other, "begin immediate");
                    release = Task.Delay(1000).ContinueWith(_ => SqliteTestFiles.Run(other, "commit"), TaskScheduler.Default);
                }
            });
            Assert.Null(error);
            await release!;
        }

        // Many short statements: SQLite asks for the memory only within one. With a reader the changes can't leave the memory.
        [Fact]
        public async Task A_transaction_that_stays_in_memory_ends_at_the_memory_limit()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from t");
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true, MaxMemoryBytes = 64_000_000, MaxConcurrentQueries = 4 }) { MinFreeDiskBytes = _ => 0 };
            var (items, error) = await RunAsync("begin;" + string.Concat(Enumerable.Repeat("insert into t(x) values (randomblob(1000000));", 200)) + "commit", places);
            Assert.Contains("(Sqlite:MaxMemoryBytes), so this one was stopped", Assert.IsType<SqliteFileException>(error).Message);
            // At SQLite's own limit, five times as high, it would be 300 MB.
            Assert.InRange(items.OfType<StatementFinished>().Count(), 0, 70);
        }

        // In WAL mode SQLite copies the changes from the -wal file into the database after the commit, so for a while they are there twice.
        [Theory]
        [InlineData("wal", 30, false)]
        [InlineData("wal", 15, true)]
        [InlineData("delete", 30, true)]
        public async Task The_reserve_counts_what_a_commit_still_needs(string journal, int megabytes, bool fits)
        {
            _files.Create("a.db", $"pragma journal_mode = {journal}");
            const long room = 40_000_000;
            long Used() => _files.Names.Sum(name => new FileInfo(_files[name]).Length);
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0, FreeDiskBytes = _ => room - Used() };
            var (_, error) = await RunAsync("begin;" + string.Concat(Enumerable.Repeat("insert into t(x) values (zeroblob(1000000));", megabytes)) + "commit", places);
            Assert.Equal(fits, error is null);
            Assert.Equal(fits ? megabytes : 0L, Value("select count(*) from t"));
            if (!fits)
            {
                Assert.StartsWith(journal == "wal" ? "The file's -wal file has " : "The disk with this server's SQLite files has less than", _describer.Describe(error!));
            }
        }

        // Of another program, which has the file open: nothing of it needs its room again, but nobody can tell.
        [Fact]
        public async Task A_large_wal_file_is_named_as_the_reason()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "pragma journal_mode = wal; insert into t(x) values (zeroblob(3000000)); pragma wal_checkpoint");
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 5_000_000, FreeDiskBytes = _ => 7_000_000 };
            var (_, error) = await RunAsync("insert into t(x) values (1)", places);
            Assert.Equal("The file's -wal file has 2.9 MB, which may be needed once more on the disk, in the file itself, and less than 4.8 MB would be left then. "
                + "So the statement was stopped and its changes undone. The -wal file goes when the last program closes the file.", _describer.Describe(error!));
            Assert.Equal(DatabaseErrorKind.Other, _describer.Classify(error!));
        }

        [Fact]
        public async Task A_statement_that_writes_leaves_room_on_the_disk()
        {
            var places = Places(minFree: long.MaxValue);
            var (_, error) = await RunAsync(Endless + "insert into t(x) select x from r", places);
            Assert.StartsWith("The disk with this server's SQLite files has less than", _describer.Describe(error!));
            Assert.Equal(0L, Value("select count(*) from t"));
            // Short ones, which end before SQLite asks anything.
            (var items, error) = await RunAsync(string.Concat(Enumerable.Repeat("insert into t(x) values (zeroblob(9000000));", 20)), places);
            Assert.StartsWith("The disk with this server's SQLite files has less than", _describer.Describe(error!));
            Assert.Empty(items.OfType<StatementFinished>());
            Assert.InRange(new FileInfo(_files["a.db"]).Length, 1, 1_000_000);
            // One that only reads doesn't need any.
            (_, error) = await RunAsync(Endless + "select count(*) from (select x from r limit 5000000)", places);
            Assert.Null(error);
        }

        // 2.13e's scripts, in the app itself: only here can they do what they say.
        [Fact]
        public async Task The_trees_scripts_run()
        {
            _files.Create("a.db", "create view v as select id from t; create view w as select id from v; create index i on t(x); insert into t values (1, 'a')");
            string view, table;
            using (var connection = _files.Open(allowWrites: true).Open("a.db"))
            {
                var scripts = new SqliteScriptGenerator(connection);
                view = await scripts.GetViewDefinition("main", "v");
                table = await scripts.GetCreateTableScript("main", "t");
            }
            Assert.Null((await RunAsync(view)).Error);
            Assert.Equal(1L, Value("select id from w"));
            Assert.Null((await RunAsync("drop table t; " + table)).Error);
            Assert.Equal("i", Value("select name from sqlite_schema where type = 'index'"));
        }

        [Fact]
        public void The_reserve_is_smaller_on_a_small_disk()
        {
            var places = new SqliteWorkPlaces(new SqliteOptions());
            Assert.Equal((500L * 1024 * 1024, 100_000_000L), (places.MinFreeDiskBytes(1_000_000_000_000), places.MinFreeDiskBytes(1_000_000_000)));
        }

        [Theory]
        [InlineData(8, "attempt to write a readonly database", SqliteErrorDescriber.NotWritableHint)]
        [InlineData(1544, "attempt to write a readonly database", SqliteErrorDescriber.NotWritableHint)]
        [InlineData(14, "unable to open database file", SqliteErrorDescriber.CantOpenHint)]
        [InlineData(5, "database is locked", SqliteErrorDescriber.LockedForWritingHint)]
        [InlineData(517, "database is locked", SqliteErrorDescriber.ChangedMeanwhileHint)]
        [InlineData(13, "database or disk is full", SqliteErrorDescriber.DiskFullHint)]
        public void An_error_of_writing_has_its_hint(int code, string words, string hint)
            => Assert.EndsWith(words + hint, _describer.Describe(SqliteFileException.From(new SqliteException($"SQLite Error {code & 0xff}: '{words}'.", code & 0xff, code))));

        [Fact]
        public async Task A_read_only_server_refuses_with_its_own_hint()
        {
            var error = await Assert.ThrowsAsync<SqliteFileException>(async () =>
            {
                await foreach (var _ in new SqliteQueryRunner(_files.Open(), new SqliteWorkPlaces(new SqliteOptions()), "a.db").StreamQuery("insert into t(x) values (1)", 100))
                {
                }
            });
            Assert.EndsWith(SqliteErrorDescriber.ReadOnlyHint, new SqliteErrorDescriber().Describe(error));
        }
    }
}

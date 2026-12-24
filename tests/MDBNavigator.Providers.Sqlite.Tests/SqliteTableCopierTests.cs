using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableCopy;
using SQLitePCL;
using System.Diagnostics;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // A copy from one SQLite table to another, with real files.
    public sealed class SqliteTableCopierTests : IDisposable
    {
        private const string Source = """
            pragma foreign_keys = off;
            create table parent(id integer primary key);
            create table t (
              id integer primary key autoincrement, -- the number
              name varchar(20) not null default 'x, (y)' collate nocase constraint "of parent" references parent(id) on delete set null deferrable initially deferred check (length(name) > 0),
              price decimal(10,2) unique references "parent",
              double_price as (price * 2) stored, day date, any_thing,
              constraint positive check (price >= 0), constraint fk foreign key (day) references parent (id) match simple on update no action not deferrable,
              foreign key (price, day) references other (a, b)
            );
            insert into t(id, name, price, day, any_thing) values (7, 'one', 1.5, '2024-01-31', x'00ff'), (9, 'two', 20, null, 5), (12, 'three', null, 20240131, 5.0);
            create index ix on t(day);
            create table s(a int, b any, primary key (a)) strict, without rowid; insert into s values (2, '2'), (1, 1.0);
            create table many(n integer primary key, x text);
            create virtual table f using fts5(a); create view v as select 1 a;
            """;
        private const string Target = """
            create table texts(id integer primary key, a text, b text, c text);
            create table numbers(id integer primary key, a real, b int, c numeric);
            create table named("A" int, extra text, missing int not null default 5, g as (a + 1));
            create table needs(a int, other text not null);
            create table self(id integer primary key, up references self(id));
            create table later(id integer primary key, up references self(id) deferrable initially deferred);
            create table replaces(id integer primary key on conflict replace, a); insert into replaces values (1, 'old');
            create virtual table f using fts5(a);
            """;

        private readonly SqliteTestFiles _files = new();

        public SqliteTableCopierTests()
        {
            _files.Create("a.db", Source);
            _files.Create("b.db", Target);
        }

        public void Dispose() => _files.Dispose();

        private static SqliteWorkPlaces Places(int runs = 2) => new(new SqliteOptions { AllowWrites = true, MaxConcurrentQueries = runs }) { MinFreeDiskBytes = _ => 0 };

        private async Task<TableCopyResult> Copy(string from, string to, TableCopyMode mode = TableCopyMode.Create, SqliteWorkPlaces? places = null, List<TableCopyStarted>? started = null,
            Func<long, Task>? onProgress = null, TimeSpan? savePatience = null, CancellationToken ct = default)
        {
            var (fromFile, fromTable) = Split(from);
            var (toFile, toTable) = Split(to);
            var folder = _files.Open(allowWrites: true);
            places ??= Places();
            await using var source = SqliteClient.Open(folder, places, fromFile);
            return await new SqliteTableCopier(folder, places, toFile) { SavePatience = savePatience }.CopyFrom(source,
                new TableCopySpec { SourceSchema = "main", SourceTable = fromTable, TargetSchema = "main", TargetTable = toTable, Mode = mode },
                one => { started?.Add(one); return Task.CompletedTask; }, onProgress ?? (_ => Task.CompletedTask), ct);

            static (string File, string Table) Split(string text) => (text.Split(':')[0], text.Split(':')[1]);
        }

        private Task<TableCopyResult> Append(string from, string to) => Copy(from, to, TableCopyMode.Append);

        private async Task<string> Refused(Func<Task> copy) => (await Assert.ThrowsAsync<InvalidScriptException>(copy)).Message;

        private string Dump(string file, string sql)
        {
            using var connection = SqliteTestFiles.Connect(_files[file]);
            return SqliteTestFiles.Run(connection, sql)?.ToString() ?? "";
        }

        private void Run(string file, string sql) => _files.Create(file, sql);

        private void Fill(int rows) => Run("a.db", $"with recursive n(i) as (select 1 union all select i + 1 from n where i < {rows}) insert into many select i, 'a text of the row ' || i from n");

        // ---- A new table ----

        [Theory]
        [InlineData("a.db")]
        [InlineData("b.db")]
        public async Task A_new_table_is_the_old_one_without_foreign_keys_indexes_and_triggers(string file)
        {
            Run("a.db", "create trigger tr after insert on t begin delete from many; end;");
            var started = new List<TableCopyStarted>();
            var result = await Copy("a.db:t", $"{file}:the \"t\" one", started: started);

            Assert.Equal(3, result.RowsCopied);
            Assert.Empty(result.Notes);
            Assert.Equal(3, Assert.Single(started).EstimatedRows);
            Assert.Equal("""
                CREATE TABLE "the ""t"" one" (
                  id integer primary key autoincrement, -- the number
                  name varchar(20) not null default 'x, (y)' collate nocase check (length(name) > 0),
                  price decimal(10,2) unique,
                  double_price as (price * 2) stored, day date, any_thing,
                  constraint positive check (price >= 0)
                )
                """.ReplaceLineEndings("\n"), Dump(file, "select sql from sqlite_schema where name = 'the \"t\" one'").ReplaceLineEndings("\n"));
            Assert.Equal("7 'one' 1.5 3.0 '2024-01-31' X'00FF', 9 'two' 20 40 NULL 5, 12 'three' NULL NULL 20240131 5.0",
                Dump(file, "select group_concat(id || ' ' || quote(name) || ' ' || quote(price) || ' ' || quote(double_price) || ' ' || quote(day) || ' ' || quote(any_thing), ', ') from \"the \"\"t\"\" one\""));
            Assert.Equal("13", Dump(file, "insert into \"the \"\"t\"\" one\"(name) values ('next') returning id"));
            Assert.Equal("0", Dump(file, "select count(*) from sqlite_schema where tbl_name like 'the%' and (type = 'trigger' or sql like 'create index%')"));
        }

        [Fact]
        public async Task Strict_and_without_rowid_stay()
        {
            Assert.Equal(2, (await Copy("a.db:s", "b.db:s")).RowsCopied);
            Assert.Equal("CREATE TABLE \"s\"(a int, b any, primary key (a)) strict, without rowid", Dump("b.db", "select sql from sqlite_schema where name = 's'"));
            Assert.Equal("1 real, 2 text", Dump("b.db", "select group_concat(a || ' ' || typeof(b), ', ') from s"));
        }

        [Theory]
        [InlineData("a.db:nothing", "b.db:x", null)]
        [InlineData("a.db:v", "b.db:x", null)]
        [InlineData("a.db:f", "b.db:x", "f is a virtual table: SQLite's module for it keeps the rows, so it can't be copied.")]
        [InlineData("a.db:t", "b.db:TEXTS", "The table can't be made: table \"TEXTS\" already exists.")]
        [InlineData("a.db:t", "b.db:sqlite_x", "The table can't be made: object name reserved for internal use: sqlite_x.")]
        public async Task What_can_not_be_copied_to_a_new_table(string from, string to, string? message)
        {
            if (message is null)
            {
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => Copy(from, to));
                return;
            }
            Assert.Equal(message, await Refused(() => Copy(from, to)));
        }

        [Fact]
        public async Task A_check_that_names_its_own_table()
        {
            Run("a.db", "create table named(a int, check (named.a > 0));");
            Assert.Equal("The table can't be made: no such column: named.a. Make the table with a script, and add the rows to it.", await Refused(() => Copy("a.db:named", "b.db:other")));
        }

        [Fact]
        public async Task Only_with_AllowWrites_and_from_a_SQLite_file()
        {
            var places = new SqliteWorkPlaces(new SqliteOptions());
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => Copy("a.db:t", "b.db:x", places: places));
        }

        [Fact]
        public async Task Between_files_with_different_encodings()
        {
            Run("u.db", "pragma encoding = 'UTF-16'; create table x(a);");
            Run("a.db", "create table e(a); insert into e values ('é 😀' || char(0) || 'z'); create table bad(a); insert into bad values ('ok'), (cast(x'61ff' as text));");
            await Copy("a.db:e", "u.db:e");
            await Copy("u.db:e", "b.db:e");
            Assert.Equal("C3A920F09F9880007A", Dump("b.db", "select hex(a) from e"));
            await Copy("a.db:bad", "b.db:bad");
            Assert.Equal("61FF", Dump("b.db", "select hex(a) from bad where rowid = 2"));
            Assert.Equal("Row 2, column a: its bytes aren't UTF-8, and the target's file keeps texts in UTF-16, where they would be other characters.", await Refused(() => Copy("a.db:bad", "u.db:bad")));
            Assert.Equal("0", Dump("u.db", "select count(*) from sqlite_schema where name = 'bad'"));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Values_keep_what_they_are_or_the_copy_stops()
        {
            Run("a.db", "create table k(a, b, c); insert into k values (5, 1.5, 'x');");
            var result = await Append("a.db:k", "b.db:texts");
            Assert.Equal(["Numbers became texts in these columns of the target, which are for texts: \"a\", \"b\"."], result.Notes);
            Assert.Equal("'5' '1.5' 'x'", Dump("b.db", "select quote(a) || ' ' || quote(b) || ' ' || quote(c) from texts"));
            await Append("a.db:k", "b.db:numbers");
            Assert.Equal("5.0 1.5 'x'", Dump("b.db", "select quote(a) || ' ' || quote(b) || ' ' || quote(c) from numbers"));

            await Stops("(9007199254740993, 0, 0)", "a: the target's column of the type real keeps about 16 digits of a number, and the value has more");
            await Stops("(9223372036854775807, 0, 0)", "a: the target's column of the type real keeps about 16 digits of a number, and the value has more");
            await Stops("(0, '007', 0)", "b: it is a text, and SQLite would make a number of it in the target's column of the type INT");
            await Stops("(0, 0, ' 5 ')", "c: it is a text, and SQLite would make a number of it in the target's column of the type numeric");
            // Bytes that aren't UTF-8 behind a number: SQLite reads only as far as the number goes.
            await Stops("(0, cast(x'3500ff' as text), 0)", "b: it is a text, and SQLite would make a number of it in the target's column of the type INT");
            await Stops("(0, 0, cast(x'2035200061ff' as text))", "c: it is a text, and SQLite would make a number of it in the target's column of the type numeric");
            await Stops("(cast(x'352e3500ff' as text), 0, 0)", "a: it is a text, and SQLite would make a number of it in the target's column of the type real");
            Run("a.db", "delete from k; insert into k values (1, cast(x'35ff' as text), 5.0);");
            await Append("a.db:k", "b.db:numbers");
            Assert.Equal("1.0 text 35FF 5", Dump("b.db", "select quote(a) || ' ' || typeof(b) || ' ' || hex(b) || ' ' || quote(c) from numbers where id = 2"));

            async Task Stops(string values, string message)
            {
                Run("a.db", $"delete from k; insert into k values (1, 1, 1), {values};");
                Assert.Equal($"Row 2, column {message}.", await Refused(() => Append("a.db:k", "b.db:numbers")), ignoreCase: true);
                Assert.Equal("1", Dump("b.db", "select count(*) from numbers"));
            }
        }

        [Fact]
        public async Task Columns_by_name()
        {
            Run("a.db", "create table k(a, \"G\", nowhere); insert into k values (1, 2, 3);");
            var started = new List<TableCopyStarted>();
            var result = await Copy("a.db:k", "b.db:named", TableCopyMode.Append, started: started);
            Assert.Equal(["nowhere"], result.SkippedColumns);
            Assert.Equal(["nowhere"], Assert.Single(started).SkippedColumns);
            Assert.Equal(["SQLite fills these columns of the target itself, so their values were not copied: \"g\"."], result.Notes);
            Assert.Equal("1 5 2", Dump("b.db", "select \"A\" || ' ' || missing || ' ' || g from named"));

            Assert.Equal("Column other of the target takes no NULL and has no default, and no column of the source goes into it.", await Refused(() => Append("a.db:k", "b.db:needs")));
            Assert.Equal("The two tables have no column names in common, so there is nothing to copy.", await Refused(() => Append("a.db:many", "b.db:named")));
            Assert.Equal("f is a virtual table: SQLite's module for it keeps the rows, so nothing can be copied into it. A script can change it.", await Refused(() => Append("a.db:k", "b.db:f")));
            Assert.Equal("A table can't be copied into itself.", await Refused(() => Append("a.db:k", "a.db:k")));
        }

        [Fact]
        public async Task Keys_and_conflict_rules()
        {
            Run("a.db", "create table k(id, up); insert into k values (1, 2), (2, null);");
            // A row that refers to a later one.
            Assert.Equal(2, (await Append("a.db:k", "b.db:self")).RowsCopied);
            Assert.Equal("Row 1: Error 1555: UNIQUE constraint failed: self.id", await Refused(() => Append("a.db:k", "b.db:self")));
            Run("a.db", "create table r(id, a); insert into r values (3, 'new'), (1, 'new');");
            Assert.Equal("Row 2: Error 1555: UNIQUE constraint failed: replaces.id", await Refused(() => Append("a.db:r", "b.db:replaces")));
            Assert.Equal("old", Dump("b.db", "select group_concat(a) from replaces"));
            Run("a.db", "insert into k values (3, 99);");
            Run("b.db", "delete from self;");
            Assert.Contains("FOREIGN KEY constraint failed. The table checks this only when all rows are in, so the row isn't known.", await Refused(() => Append("a.db:k", "b.db:self")));
            Run("a.db", "delete from k; insert into k values (null, null);");
            Assert.Equal("Row 1, column id: it is NULL, and SQLite would store the next number instead.", await Refused(() => Append("a.db:k", "b.db:self")));
            Assert.Equal("0", Dump("b.db", "select count(*) from self"));
        }

        [Fact]
        public async Task A_trigger_that_changes_the_source_does_not_change_the_copy()
        {
            Fill(1000);
            Run("a.db", "create table into_it(n integer primary key, x text); create trigger tr after insert on into_it begin delete from many where n > new.n; insert into many values (new.n + 100000, 'more'); end;");
            Assert.Equal(1000, (await Append("a.db:many", "a.db:into_it")).RowsCopied);
            Assert.Equal("1000", Dump("a.db", "select max(n) from into_it"));
        }

        // What is written waits in memory for the copy's own second connection, which reads the same file. Waiting for that one's lock would be
        // for nothing, and longer here than the copy may take.
        [Fact]
        public async Task A_copy_does_not_wait_for_itself()
        {
            Fill(200_000);
            Run("a.db", "create table into_it(n integer primary key, x text); create trigger tr after insert on into_it when new.n < 0 begin select 1; end;");
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0, WaitForLocks = TimeSpan.FromSeconds(30) };
            var clock = Stopwatch.StartNew();
            Assert.Equal(200_000, (await Copy("a.db:many", "a.db:into_it", TableCopyMode.Append, places)).RowsCopied);
            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(25));
        }

        // ---- Two files at once ----

        // The source's connection waits by the same rules, with a time of its own, and Stop ends that too.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_locked_source(bool isStopped)
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0, WaitForLocks = TimeSpan.FromSeconds(isStopped ? 30 : 1) };
            var folder = _files.Open(allowWrites: true);
            using var stop = new CancellationTokenSource();
            var clock = new Stopwatch();
            var work = await SqliteWork.StartAsync(places, folder, "b.db", true, work =>
            {
                work.Execute("BEGIN IMMEDIATE");
                work.NoWaitUntilTheEnd();
                work.AlsoRead(folder, "a.db", source =>
                {
                    SqliteTestFiles.Run(other, "begin exclusive");
                    stop.CancelAfter(500);
                    clock.Start();
                    source.Execute("BEGIN");
                    SqliteEditTable.Rows(source, "SELECT name FROM t WHERE id > ?1", "0");
                });
            }, null, default);
            using var stopping = stop.Token.Register(() =>
            {
                if (isStopped)
                {
                    work.Stop();
                }
            });
            var error = await Record.ExceptionAsync(() => work.Done);
            SqliteTestFiles.Run(other, "rollback");
            if (isStopped)
            {
                Assert.IsAssignableFrom<OperationCanceledException>(error);
                Assert.InRange(clock.ElapsedMilliseconds, 400, 3000);
            }
            else
            {
                Assert.Equal(raw.SQLITE_BUSY, Assert.IsType<SqliteFileException>(error).SqliteErrorCode);
                Assert.InRange(clock.ElapsedMilliseconds, 900, 4000);
            }
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(2, false)]
        [InlineData(2, true)]
        public async Task Two_copies_in_opposite_directions_both_end(int runs, bool wal)
        {
            Fill(60_000);
            Run("b.db", (wal ? "pragma journal_mode = wal;" : "") + "create table back(n integer primary key, x text); with recursive n(i) as (select 1 union all select i + 1 from n where i < 60000) insert into back select i, 'a text of the row ' || i from n");
            var places = Places(runs);
            var results = await Task.WhenAll(Copy("a.db:many", "b.db:one", places: places), Copy("b.db:back", "a.db:two", places: places));
            Assert.Equal([60_000, 60_000], results.Select(result => result.RowsCopied));
            Assert.Equal("60000 60000", Dump("b.db", "select count(*) from one") + " " + Dump("a.db", "select count(*) from two"));
        }

        [Fact]
        public async Task A_reader_of_the_target_does_not_slow_it_down()
        {
            Fill(60_000);
            using var reader = SqliteTestFiles.Connect(_files["b.db"]);
            SqliteTestFiles.Run(reader, "begin; select * from texts;");
            var clock = Stopwatch.StartNew();
            var copy = Copy("a.db:many", "b.db:one", savePatience: TimeSpan.FromSeconds(1));
            var error = await Assert.ThrowsAnyAsync<SqliteFileException>(() => copy);
            Assert.Equal(raw.SQLITE_BUSY, error.SqliteErrorCode);
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(20));
        }

        // ---- Stop and errors ----

        [Fact]
        public async Task Stop_leaves_nothing()
        {
            Fill(400_000);
            using var stop = new CancellationTokenSource();
            var seen = 0L;
            var copy = Copy("a.db:many", "b.db:one", onProgress: rows => { seen = rows; stop.Cancel(); return Task.CompletedTask; }, ct: stop.Token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy);
            Assert.True(seen > 0);
            Assert.Equal("0", Dump("b.db", "select count(*) from sqlite_schema where name = 'one'"));
            Assert.Equal(["a.db", "b.db"], _files.Names);
        }

        // SQLite asks for the free space while it writes, so a disk that hangs there keeps it inside one call.
        [Fact]
        public async Task Stop_while_the_disk_does_not_answer()
        {
            Fill(1_000_000);
            using var disk = new HangingDisk();
            var clock = new Stopwatch();
            var copy = Copy("a.db:many", "b.db:one", places: disk.Places, onProgress: _ => { disk.Hang(); clock.Start(); return Task.CompletedTask; }, ct: disk.Stop.Token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy);
            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
            await disk.AnswerAsync(_files.Open(), "b.db");
            Assert.Equal("0", Dump("b.db", "select count(*) from sqlite_schema where name = 'one'"));
        }

        // The rows are saved, and only the closing of the file fails or takes longer than anybody waits.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Stop_after_the_rows_are_saved(bool closingFails)
        {
            using var stop = new CancellationTokenSource();
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true })
            {
                MinFreeDiskBytes = _ => 0, GiveUpAfter = TimeSpan.FromMilliseconds(200),
                BeforeClosing = () =>
                {
                    stop.Cancel();
                    if (closingFails)
                    {
                        throw new IOException("closing");
                    }
                    Thread.Sleep(1500);
                }
            };
            Assert.Equal(3, (await Copy("a.db:t", "b.db:one", places: places, ct: stop.Token)).RowsCopied);
            Assert.Equal("3", Dump("b.db", "select count(*) from one"));
            await Task.Delay(2000);
        }

        [Fact]
        public async Task An_error_of_the_callers_ends_the_copy()
        {
            Fill(400_000);
            Assert.Equal("no", (await Assert.ThrowsAsync<IOException>(() => Copy("a.db:many", "b.db:one", onProgress: _ => throw new IOException("no")))).Message);
            Assert.Equal("0", Dump("b.db", "select count(*) from sqlite_schema where name = 'one'"));
        }

        [Fact]
        public async Task A_row_that_is_too_long()
        {
            Run("a.db", "create table big(a, b, c, d); insert into big values (1, 2, 3, 4), (zeroblob(9000000), zeroblob(9000000), zeroblob(9000000), zeroblob(9000000));");
            Assert.Equal("Row 2 is too long: a copy takes at most 32 MB in a row.", await Refused(() => Copy("a.db:big", "b.db:big")));
        }

        [Fact]
        public async Task No_free_place()
        {
            var places = Places(1);
            var hold = new ManualResetEventSlim();
            var work = await SqliteWork.StartAsync(places, _files.Open(), "a.db", false, _ => hold.Wait(), null, default);
            var folder = _files.Open(allowWrites: true);
            await using var source = SqliteClient.Open(folder, places, "a.db");
            var copier = new SqliteTableCopier(folder, places, "b.db") { Timeout = TimeSpan.FromMilliseconds(200) };
            Assert.Equal(SqliteTableCopier.NoFreePlace, await Refused(() => copier.CopyFrom(source, new TableCopySpec { SourceSchema = "main", SourceTable = "t", TargetSchema = "main", TargetTable = "x", Mode = TableCopyMode.Create }, _ => Task.CompletedTask, _ => Task.CompletedTask)));
            hold.Set();
            await work.Done;
        }

        // Refused before SQLite starts its module, while the copy already has the target's write lock.
        [Theory]
        [MemberData(nameof(SqliteCompletionTests.VirtualTablesOverViews), MemberType = typeof(SqliteCompletionTests))]
        public async Task A_virtual_table_that_can_not_be_read_safely_is_not_started(string attack, string sql)
        {
            _files.Create("bad.db", sql);
            raw.sqlite3_memory_highwater(1);

            Assert.Equal(SqliteVirtualTable.Refusal, (await Assert.ThrowsAsync<SqliteFileException>(() => Copy("bad.db:f", "b.db:x"))).Message);
            Assert.Equal(SqliteVirtualTable.Refusal, (await Assert.ThrowsAsync<SqliteFileException>(() => Append("b.db:texts", "bad.db:f"))).Message);
            // Across types too.
            var reader = new SqliteTransferReader(_files.Open(), Places(), "bad.db");
            Assert.Equal(SqliteVirtualTable.Refusal, (await Assert.ThrowsAsync<SqliteFileException>(() => reader.Describe("main", "f"))).Message);
            Assert.Equal(SqliteVirtualTable.Refusal, (await Assert.ThrowsAsync<SqliteFileException>(() => reader.Open("main", "f"))).Message);
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 40_000_000);
            Assert.NotEmpty(attack);
        }
    }
}

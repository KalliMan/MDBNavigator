using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // SQLite's two halves of a copy between database types, with real files. The other server is the test itself.
    public sealed class SqliteTransferTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();

        public SqliteTransferTests() => _files.Create("a.db", """
            create table t(id integer primary key, day date, price decimal(10,2), any_thing);
            insert into t values (1, '2024-01-31', 1.5, 5), (2, '2024-02-01 00:00:00', null, 'x'), (5, null, 20, 5.0);
            create table bad(id integer primary key, day date, n int); insert into bad values (1, '2024-01-31', 1), (7, 1706659200, 2), (8, 'soon', 'x');
            create table many(n integer primary key, d datetime);
            create table into_it(id integer primary key, s text not null, n int);
            create table self(id integer primary key, up references self(id));
            create virtual table f using fts5(a); create view v as select 1 a;
            """);

        public void Dispose() => _files.Dispose();

        private static readonly SqliteWorkPlaces Usual = Places();

        private static SqliteWorkPlaces Places(int runs = 2, bool allowWrites = true) => new(new SqliteOptions { AllowWrites = allowWrites, MaxConcurrentQueries = runs }) { MinFreeDiskBytes = _ => 0 };

        private SqliteTransferReader Reader(TimeSpan? look = null, SqliteWorkPlaces? places = null) => new(_files.Open(), places ?? Usual, "a.db") { Look = look ?? SqliteTransferReader.UsualLook };

        private SqliteTransferWriter Writer(TimeSpan? patience = null, SqliteWorkPlaces? places = null)
            => new(_files.Open(allowWrites: true), places ?? Usual, "a.db") { Patience = patience ?? SqliteTransferWriter.UsualPatience };

        private string Dump(string sql)
        {
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            return SqliteTestFiles.Run(connection, sql)?.ToString() ?? "";
        }

        private void Fill(int rows) => Dump($"with recursive n(i) as (select 1 union all select i + 1 from n where i < {rows}) insert into many select i, '2024-01-31 10:00:00' from n");

        // ---- Reading ----

        [Fact]
        public async Task The_review_looks_at_the_values()
        {
            var table = await Reader().Describe("main", "t");
            Assert.Equal(["Int64", "Date", "Decimal(10,2)", "Text"], table.Columns.Select(column => column.Type.ToString()));
            Assert.All(table.Columns, column => Assert.Null(column.StopsIf));
            Assert.Empty(table.Remarks);
            Assert.Equal((3L, "id"), (table.EstimatedRows!.Value, Assert.Single(table.Key).Name));

            table = await Reader().Describe("main", "bad");
            Assert.Equal([null, "Row 2 has a value that stops the copy: it is a number, in a column of the type date.", "Row 3 has a value that stops the copy: it is a text, in a column of the type INT."],
                table.Columns.Select(column => column.Remarks.SingleOrDefault(remark => remark.Weight == TransferRemarkWeight.Blocks)?.Text));
        }

        [Fact]
        public async Task A_look_without_enough_time_says_so()
        {
            Fill(300_000);
            var table = await Reader(TimeSpan.FromMilliseconds(100)).Describe("main", "many");
            Assert.Matches("^Only the first [0-9,]+ rows were looked at. A value in a later one can still stop the copy.$", Assert.Single(table.Remarks).Text);
            Assert.Equal("a value isn't written as 2024-01-31 13:45:00, or has a time zone", table.Columns[1].StopsIf);
        }

        [Fact]
        public async Task The_rows()
        {
            await using var source = await Reader().Open("main", "t");
            Assert.NotNull(source.Table.Columns[1].StopsIf);
            var columns = source.Table.Columns;
            var rows = await source.ReadRows([columns[3], columns[1], columns[0]]).ToListAsync();
            Assert.Equal(["5|2024-01-31|1", "x|2024-02-01|2", "5.0||5"], rows.Select(row => string.Join('|', row)));
            Assert.Equal("Column day: Some of the dates had the time 00:00:00, which is left out.", Assert.Single(source.RowRemarks).Text);
        }

        [Fact]
        public async Task A_value_that_stops_the_copy()
        {
            await using var source = await Reader().Open("main", "bad");
            var error = await Assert.ThrowsAsync<TransferValueException>(async () => await source.ReadRows([source.Table.Columns[1], source.Table.Columns[0]]).ToListAsync());
            Assert.Equal(("day", 2L), (error.Column, error.Row));
            Assert.Equal("Row 2, column day: it is a number, in a column of the type date.", error.Message);
            Assert.Equal("The row with id = 7, column day: it is a number, in a column of the type date. The value is \"1706659200\".", error.MessageWithValue);
        }

        [Fact]
        public async Task What_can_not_be_read()
        {
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => Reader().Describe("main", "v"));
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => Reader().Open("main", "nothing"));
            Assert.Equal("f is a virtual table: SQLite's module for it keeps the rows, so it can't be copied.", (await Assert.ThrowsAsync<InvalidScriptException>(() => Reader().Open("main", "f"))).Message);
        }

        [Fact]
        public async Task A_source_gives_its_place_and_its_lock_back()
        {
            Fill(100_000);
            var places = Places(1);
            // Never read, read halfway, and stopped.
            await (await Reader(places: places).Open("main", "many")).DisposeAsync();
            await using (var half = await Reader(places: places).Open("main", "many"))
            {
                await foreach (var _ in half.ReadRows(half.Table.Columns))
                {
                    break;
                }
            }
            await using (var stopped = await Reader(places: places).Open("main", "many"))
            {
                using var stop = new CancellationTokenSource();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await foreach (var _ in stopped.ReadRows(stopped.Table.Columns, stop.Token))
                    {
                        stop.Cancel();
                    }
                });
            }
            Assert.Equal(3, (await Reader(places: places).Describe("main", "t")).EstimatedRows);
            Dump("delete from many");
        }

        // Two characters for a byte of a blob. SQLite's own copy counts bytes, and takes such a row.
        [Fact]
        public async Task A_row_that_is_too_long()
        {
            Dump("create table big(a blob, b blob, c text); insert into big values (zeroblob(8000000), zeroblob(8000000), '1554431'), (zeroblob(8000000), zeroblob(8000000), 'ü'), (null, zeroblob(9000000), printf('%.*c', 8000000, 'x'))");
            const string tooLong = "Row {0} is too long: as text it has more than 33,554,432 characters, the most that a copy to another database type takes in a row (binary data has two a byte).";
            await using (var source = await Reader().Open("main", "big"))
            {
                Assert.Equal([32_000_007L, 32_000_001L, 26_000_000L], await source.ReadRows(source.Table.Columns).Select(SqliteRowPipe.CharactersOf).ToListAsync());
            }
            // The limit itself, and one more: 2 * 9,000,000 + 2 * 7,777,216 is 33,554,432.
            Dump("delete from big; insert into big values (zeroblob(9000000), zeroblob(7777216), null), (zeroblob(9000000), zeroblob(7777216), '5')");
            await using (var source = await Reader().Open("main", "big"))
            {
                Assert.Equal(string.Format(tooLong, 2), (await Assert.ThrowsAsync<InvalidScriptException>(async () => await source.ReadRows(source.Table.Columns).ToListAsync())).Message);
            }
            Dump("delete from big; insert into big values (zeroblob(9000000), zeroblob(9000000), null)");
            await using (var source = await Reader().Open("main", "big"))
            {
                Assert.Equal(string.Format(tooLong, 1), (await Assert.ThrowsAsync<InvalidScriptException>(async () => await source.ReadRows(source.Table.Columns).ToListAsync())).Message);
            }
            // By characters, not by bytes: 36 million bytes.
            Dump("create table wide(a text, b text, c text, d text); insert into wide select t, t, t, t from (select replace(hex(zeroblob(2250000)), '0', 'ü') as t); insert into wide values (1, 2, 3, 4)");
            await using (var source = await Reader().Open("main", "wide"))
            {
                Assert.Equal(2, await source.ReadRows(source.Table.Columns).CountAsync());
            }
        }

        // How SQLite's own rule for a key looks to others.
        [Fact]
        public async Task A_NULL_in_the_key_is_said()
        {
            Dump("create table k(code text primary key, x int); insert into k values ('a', null), (null, 1), (null, 2)");
            var columns = (await Reader().Describe("main", "k")).Columns;
            Assert.Equal((TransferRemarkWeight.Fact, "Row 2 is NULL here, in a column of the primary key. SQLite allows that; other databases don't."), (Assert.Single(columns[0].Remarks).Weight, columns[0].Remarks[0].Text));
            Assert.True(columns[0].IsNullable);
            Assert.Empty(columns[1].Remarks);
        }

        // ---- Writing ----

        private static SharedTable Table(params (string Name, SharedType Type)[] columns) => new()
        {
            Schema = "s", Name = "t", Columns = columns.Select((column, i) => new SharedColumn { Name = column.Name, Type = column.Type, SourceType = "x", IsNullable = i > 0, KeyPosition = i == 0 ? 1 : null, IsNumbered = i == 0 }).ToList()
        };

        private static readonly SharedTable Simple = Table(("id", SharedType.Int32), ("s", SharedType.Text(20)));

        private static TableCopySpec Spec(string table, TableCopyMode mode = TableCopyMode.Create) => new() { SourceSchema = "s", SourceTable = "t", TargetSchema = "main", TargetTable = table, Mode = mode };

        private static Task Nothing<T>(T _) => Task.CompletedTask;

        private static async IAsyncEnumerable<string?[]> Endless(TimeSpan pause = default, [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var i = 1; ; i++)
            {
                yield return [$"{i}", "x"];
                if (pause > TimeSpan.Zero && i == 1000)
                {
                    await Task.Delay(pause, ct);
                }
                ct.ThrowIfCancellationRequested();
            }
        }

        [Fact]
        public async Task A_new_table()
        {
            var table = Table(("id", SharedType.Int64), ("ok", SharedType.Boolean), ("price", SharedType.Decimal(10, 2)), ("f", SharedType.Float64), ("s", SharedType.Text(20)), ("b", SharedType.Binary()), ("at", SharedType.Instant(3)));
            var source = new FakeTransferSource(table, ["41", "true", "12.5", "1E-07", "007 é😀", "00FF", "2024-01-31 10:00:00+01:00"], ["-5", null, null, "-Infinity", "", null, null]);
            var started = new List<TableCopyStarted>();
            Assert.Null((await Writer().Review(table, Spec("new"))).Blocker);
            var result = await Writer().Write(source, Spec("new"), one => { started.Add(one); return Task.CompletedTask; }, Nothing);
            Assert.Equal(2, result.RowsCopied);
            Assert.Equal("Said by the rows.", result.Notes[^1]);
            Assert.Single(started);
            Assert.Equal("-5 NULL NULL -9.0e+999 '' NULL NULL, 41 1 12.5 1.0e-07 '007 é😀' X'00FF' '2024-01-31 10:00:00+01:00'",
                Dump("select group_concat(id || ' ' || quote(ok) || ' ' || quote(price) || ' ' || quote(f) || ' ' || quote(s) || ' ' || quote(b) || ' ' || quote(at), ', ') from new"));
            Assert.Equal("42", Dump("insert into new(s) values ('next') returning id"));

            Assert.Equal("The table can't be made: table \"NEW\" already exists.", (await Writer().Review(table, Spec("NEW"))).Blocker);
            Assert.Equal("The table can't be made: duplicate column name: ID.", (await Writer().Review(Table(("id", SharedType.Int16), ("ID", SharedType.Int16)), Spec("x"))).Blocker);
        }

        [Fact]
        public async Task An_existing_table()
        {
            Assert.Equal(1, (await Writer().Write(new FakeTransferSource(Simple, ["3", "x"]), Spec("into_it", TableCopyMode.Append), Nothing, Nothing)).RowsCopied);
            var error = await Assert.ThrowsAsync<TransferValueException>(() => Writer().Write(new FakeTransferSource(Simple, ["4", "x"], ["5", null]), Spec("into_it", TableCopyMode.Append), Nothing, Nothing));
            Assert.Equal("The row with id = 5, column s: the target's column takes no NULL.", error.MessageWithValue);
            Assert.Equal("Row 2: Error 1555: UNIQUE constraint failed: into_it.id",
                (await Assert.ThrowsAsync<InvalidScriptException>(() => Writer().Write(new FakeTransferSource(Simple, ["4", "x"], ["3", "y"]), Spec("into_it", TableCopyMode.Append), Nothing, Nothing))).Message);
            Assert.Equal("1", Dump("select count(*) from into_it"));
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => Writer().Review(Simple, Spec("nothing", TableCopyMode.Append)));
            // A row that refers to a later one.
            Assert.Equal(2, (await Writer().Write(new FakeTransferSource(Table(("id", SharedType.Int32), ("up", SharedType.Int32)), ["1", "2"], ["2", null]), Spec("self", TableCopyMode.Append), Nothing, Nothing)).RowsCopied);
        }

        [Fact]
        public async Task Only_with_AllowWrites()
        {
            var places = Places(allowWrites: false);
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => Writer(places: places).Review(Simple, Spec("x")));
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => Writer(places: places).Write(new FakeTransferSource(Simple), Spec("x"), Nothing, Nothing));
        }

        [Fact]
        public async Task An_error_of_the_source_comes_out_as_it_is()
        {
            async IAsyncEnumerable<string?[]> Rows()
            {
                yield return ["1", "x"];
                await Task.Yield();
                throw new IOException("the other server");
            }
            var source = new FakeTransferSource(Simple, Rows());
            Assert.Equal("the other server", (await Assert.ThrowsAsync<IOException>(() => Writer().Write(source, Spec("new"), Nothing, Nothing))).Message);
            Assert.Equal((false, "0"), (source.IsReading, Dump("select count(*) from sqlite_schema where name = 'new'")));
        }

        [Fact]
        public async Task Stop_and_an_error_of_the_callers_leave_nothing()
        {
            using var stop = new CancellationTokenSource();
            var source = new FakeTransferSource(Simple, Endless());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer().Write(source, Spec("new"), Nothing, _ => { stop.Cancel(); return Task.CompletedTask; }, stop.Token));
            Assert.False(source.IsReading);
            source = new FakeTransferSource(Simple, Endless());
            await Assert.ThrowsAsync<IOException>(() => Writer().Write(source, Spec("new"), Nothing, _ => throw new IOException("no")));
            Assert.False(source.IsReading);
            source = new FakeTransferSource(Simple, Endless());
            await Assert.ThrowsAsync<IOException>(() => Writer().Write(source, Spec("new"), _ => throw new IOException("no"), Nothing));
            Assert.Null(source.Asked);
            Assert.Equal("0", Dump("select count(*) from sqlite_schema where name = 'new'"));
        }

        [Fact]
        public async Task Stop_while_the_disk_does_not_answer()
        {
            using var disk = new HangingDisk();
            var clock = new Stopwatch();
            var source = new FakeTransferSource(Simple, Endless());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Writer(places: disk.Places).Write(source, Spec("new"), Nothing, _ => { disk.Hang(); clock.Start(); return Task.CompletedTask; }, disk.Stop.Token));
            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
            Assert.False(source.IsReading);
            await disk.AnswerAsync(_files.Open(), "a.db");
            Assert.Equal("0", Dump("select count(*) from sqlite_schema where name = 'new'"));
        }

        [Fact]
        public async Task A_STRICT_table_takes_whole_numbers_only()
        {
            Dump("create table st(id integer primary key, s int) strict");
            var table = Table(("id", SharedType.Int32), ("s", SharedType.Decimal(10, 2)));
            var review = await Writer().Review(table, Spec("st", TableCopyMode.Append));
            Assert.Null(review.Blocker);
            Assert.Equal("a number isn't a whole number of 64 bits, because the target is a STRICT table", review.Columns[1].StopsIf);
            Assert.Equal(1, (await Writer().Write(new FakeTransferSource(table, ["1", "2.00"]), Spec("st", TableCopyMode.Append), Nothing, Nothing)).RowsCopied);
            var error = await Assert.ThrowsAsync<TransferValueException>(() => Writer().Write(new FakeTransferSource(table, ["2", "1.5"]), Spec("st", TableCopyMode.Append), Nothing, Nothing));
            Assert.Equal("The row with id = 2, column s: it isn't a whole number of 64 bits, and the target's column of the type INT is in a STRICT table, which takes nothing else. The value is \"1.5\".", error.MessageWithValue);
        }

        [Fact]
        public async Task A_silent_source_does_not_keep_the_file()
        {
            var source = new FakeTransferSource(Simple, Endless(TimeSpan.FromMinutes(5)));
            var clock = Stopwatch.StartNew();
            Assert.Equal(SqliteTransferWriter.SourceIsSilent, (await Assert.ThrowsAsync<InvalidScriptException>(() => Writer(TimeSpan.FromSeconds(1)).Write(source, Spec("new"), Nothing, Nothing))).Message);
            // The limit's timer may be a few milliseconds early.
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
            Assert.False(source.IsReading);
        }

        [Fact]
        public async Task The_file_is_free_until_the_first_rows_are_there_and_checked_again_then()
        {
            var first = new TaskCompletionSource();
            async IAsyncEnumerable<string?[]> Rows()
            {
                await first.Task;
                yield return ["1", "x"];
            }
            var started = new TaskCompletionSource();
            var copy = Writer().Write(new FakeTransferSource(Simple, Rows()), Spec("into_it", TableCopyMode.Append), _ => { started.SetResult(); return Task.CompletedTask; }, Nothing);
            await started.Task;
            Dump("alter table into_it drop column s; alter table into_it add column s varchar(9)");
            first.SetResult();
            Assert.Equal(SqliteTransferWriter.TargetChanged, (await Assert.ThrowsAsync<InvalidScriptException>(() => copy)).Message);
        }

        [Fact]
        public async Task From_one_file_to_itself_with_both_halves_and_one_reader_of_the_source()
        {
            Fill(50_000);
            await using var source = await Reader().Open("main", "many");
            // The source's lock is there until its last row: the copy waits for it at the end only.
            Assert.Equal(50_000, (await Writer().Write(source, Spec("twice"), Nothing, Nothing)).RowsCopied);
            Assert.Equal("50000", Dump("select count(*) from twice"));
        }
    }
}

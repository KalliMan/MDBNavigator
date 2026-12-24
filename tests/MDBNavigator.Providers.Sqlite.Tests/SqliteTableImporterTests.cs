using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableImport;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Import and its script, with real files.
    public sealed class SqliteTableImporterTests : IDisposable
    {
        private const string Setup = """
            create table t(id integer primary key, n int not null, s text, b blob, g as (n * 2));
            insert into t(id, n, s) values (1, 5, 'one');
            create table keyed(a text, b text, v, primary key (a, b));
            create table rule(id integer primary key, u unique on conflict replace); insert into rule values (1, 'a');
            create table child(id integer primary key, t references t(id), later references t(id) deferrable initially deferred);
            create table tr(v); create table log(v);
            create trigger tr_i before insert on tr when new.v = 'no' begin select raise(ignore); end;
            create trigger tr_f before insert on tr when new.v = 'back' begin select raise(rollback, 'not this one'); end;
            create trigger tr_l after insert on tr begin insert into log values (new.v), (new.v); end;
            create table strict_t(i integer, a any) strict;
            create virtual table f using fts5(a);
            create view v as select * from t; create index ix on t(n);
            """;

        private readonly SqliteTestFiles _files = new();

        public SqliteTableImporterTests() => _files.Create("a.db", Setup);

        public void Dispose()
        {
            foreach (var file in new DirectoryInfo(_files.Folder).EnumerateFiles())
            {
                file.IsReadOnly = false;
            }
            _files.Dispose();
        }

        private static SqliteWorkPlaces Places(long minFree = 0, TimeSpan? giveUpAfter = null, SqliteOptions? options = null)
            => new(options ?? new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => minFree, GiveUpAfter = giveUpAfter ?? TimeSpan.FromSeconds(10) };

        private SqliteTableImporter Importer(SqliteWorkPlaces? places = null, TimeSpan? patience = null, TimeSpan? savePatience = null, TimeSpan? timeout = null) => new(_files.Open(allowWrites: true), places ?? Places(), "a.db")
        {
            Patience = patience ?? SqliteTableImporter.UsualPatience, SavePatience = savePatience, Timeout = timeout ?? SqliteTableImporter.UsualTimeout
        };

        private static TableImportSpec New(string table, params (string Name, ImportColumnType Type)[] columns)
            => new() { Schema = "main", Table = table, Mode = TableImportMode.Create, Columns = columns.Select(column => new ImportColumn(column.Name, column.Type)).ToList() };

        private static TableImportSpec Into(string table, params string[] columns)
            => new() { Schema = "main", Table = table, Mode = TableImportMode.Append, Columns = columns.Select(column => new ImportColumn(column, null)).ToList() };

        private static readonly TableImportSpec Numbers = New("numbers", ("n", ImportColumnType.Integer));

        private static async IAsyncEnumerable<string?[]> Rows(IEnumerable<string?[]> rows, Func<Task>? atTheEnd = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                yield return row;
            }
            await (atTheEnd?.Invoke() ?? Task.CompletedTask);
        }

        private static IAsyncEnumerable<string?[]> Rows(params string?[][] rows) => Rows((IEnumerable<string?[]>)rows);

        private static IEnumerable<string?[]> Count(int to) => Enumerable.Range(1, to).Select(i => new string?[] { $"{i}" });

        private string Dump(string sql)
        {
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            return SqliteTestFiles.Run(connection, sql)?.ToString() ?? "";
        }

        private bool Exists(string table) => Dump($"select count(*) from sqlite_schema where name = '{table}'") == "1";

        // ---- What is written ----

        [Fact]
        public async Task A_new_table()
        {
            var spec = New("odd \"name\" é", ("a b", ImportColumnType.Integer), ("rowid", ImportColumnType.Numeric), ("_rowid_", ImportColumnType.Boolean), ("oid", ImportColumnType.Text), ("day", ImportColumnType.Date));
            Assert.Equal(3, await Importer().Import(spec, Rows(["1", "1.50", "yes", "007", "2024-01-31"], ["-9223372036854775808", "2", "0", "", "31.1."], [null, null, null, null, null])));
            Assert.Equal("integer 1 real 1.5 integer 1 text '007' text '2024-01-31', integer -9223372036854775808 real 2.0 integer 0 text '' text '31.1.', null NULL null NULL null NULL null NULL null NULL",
                Dump("select group_concat(typeof(\"a b\") || ' ' || quote(\"a b\") || ' ' || typeof(\"rowid\") || ' ' || quote(\"rowid\") || ' ' || typeof(\"_rowid_\") || ' ' || quote(\"_rowid_\") || ' ' || typeof(oid) || ' ' || quote(oid) || ' ' || typeof(day) || ' ' || quote(day), ', ') from \"odd \"\"name\"\" é\""));
            Assert.Equal("CREATE TABLE \"odd \"\"name\"\" é\" (\n    \"a b\" integer,\n    \"rowid\" real,\n    \"_rowid_\" boolean,\n    \"oid\" text,\n    \"day\" text\n)", Dump("select sql from sqlite_schema where name like 'odd%'"));
            Assert.Equal(["a.db"], _files.Names);
        }

        [Fact]
        public async Task A_file_without_rows_makes_the_table()
        {
            Assert.Equal(0, await Importer().Import(Numbers, Rows()));
            Assert.True(Exists("numbers"));
        }

        [Fact]
        public async Task An_existing_table()
        {
            Assert.Equal(2, await Importer().Import(Into("t", "b", "n", "s"), Rows(["0x00ff", "7", "x'5'"], [null, "8", null])));
            Assert.Equal("1 5 'one' NULL, 2 7 'x''5''' X'00FF', 3 8 NULL NULL", Dump("select group_concat(id || ' ' || n || ' ' || quote(s) || ' ' || quote(b), ', ') from t"));
            await Importer().Import(Into("strict_t", "i", "a"), Rows(["5", "5"]));
            Assert.Equal("integer text", Dump("select typeof(i) || ' ' || typeof(a) from strict_t"));
        }

        [Fact]
        public async Task A_file_in_WAL_mode_and_one_in_UTF_16()
        {
            _files.Create("b.db", "pragma encoding = 'UTF-16le'; pragma journal_mode = wal; create table x(a);");
            Assert.Equal(1, await new SqliteTableImporter(_files.Open(allowWrites: true), Places(), "b.db").Import(New("n", ("t", ImportColumnType.Text)), Rows(["é😀"])));
            using (var connection = SqliteTestFiles.Connect(_files["b.db"]))
            {
                Assert.Equal("é😀", SqliteTestFiles.Run(connection, "select t from n"));
            }
            Assert.Equal(["a.db", "b.db"], _files.Names);
        }

        [Fact]
        public async Task The_script_does_the_same()
        {
            var spec = New("n", ("id", ImportColumnType.Integer), ("amount", ImportColumnType.Numeric), ("note", ImportColumnType.Text));
            string?[][] rows = [["1", "5", "it's"], ["2", null, "two\nlines"], ["3", "1.25", ""]];
            var script = await Importer().BuildScript(spec, rows, moreRows: true);
            Assert.Equal("""
                -- Import into "n": the first 3 rows of the file. Import sends every row.
                -- For the sqlite3 program: type .bail on first, or it goes on after an error and saves the other rows.
                BEGIN IMMEDIATE;

                CREATE TABLE "n" (
                    "id" integer,
                    "amount" real,
                    "note" text
                );

                INSERT INTO "n" ("id", "amount", "note") VALUES
                    (1, 5.0, 'it''s'),
                    (2, NULL, ('two' || char(10) || 'lines')),
                    (3, 1.25, '');

                COMMIT;
                """.ReplaceLineEndings("\n"), script);
            Assert.False(Exists("n"));

            const string dump = "select group_concat(quote(id) || quote(amount) || quote(note), ';') from n";
            await RunAsync(script);
            var byScript = Dump(dump);
            await RunAsync("drop table n");
            await Importer().Import(spec, Rows(rows));
            Assert.Equal(byScript, Dump(dump));

            script = await Importer().BuildScript(Into("rule", "u"), [["b"]], moreRows: false);
            Assert.Contains("-- Import into \"rule\": 1 rows.\n", script);
            Assert.Contains("and PRAGMA foreign_keys = ON; or it doesn't check them.\n", script);
            Assert.EndsWith("BEGIN IMMEDIATE;\n\nINSERT OR ABORT INTO \"rule\" (\"u\") VALUES\n    ('b');\n\nCOMMIT;", script);
        }

        // The most the script can hold: 1,000 rows, here with values that take a function each.
        [Fact]
        public async Task A_long_script_runs()
        {
            var columns = Enumerable.Range(0, 100).Select(i => ($"c{i}", ImportColumnType.Text)).ToArray();
            var script = await Importer().BuildScript(New("wide", columns), Enumerable.Range(0, 1000).Select(row => columns.Select(column => (string?)$"{row}\n{column.Item1}").ToArray()).ToList(), moreRows: false);
            await RunAsync(script);
            Assert.Equal("1000 999\nc99", Dump("select count(*) || ' ' || (select c99 from wide order by rowid desc limit 1) from wide"));
        }

        // Line breaks are values of their own to SqliteValueLimit, and the more of them an INSERT has, the shorter may its longest row be.
        [Fact]
        public async Task A_script_with_line_breaks_and_a_long_text_runs()
        {
            static string Lines(int breaks, int length) => string.Join('\n', Enumerable.Repeat(new string('x', length / (breaks + 1)), breaks + 1));
            var notes = Enumerable.Repeat(new string?[] { Lines(10, 2000) }, 99).Append([new('y', 100_000)]).ToList();
            var script = await RunsAsync(["note"], notes);
            // Not more INSERTs than needed.
            Assert.InRange(script.Split("INSERT INTO").Length - 1, 2, 10);
            Assert.Contains(" || char(10) || ", script);

            // The long text first, and one of the length that a file's record may have.
            await RunsAsync(["note"], notes.AsEnumerable().Reverse().ToList());
            await RunsAsync(["note"], [[new('z', 1_000_000)], .. notes]);

            var columns = Enumerable.Range(0, 100).Select(i => $"c{i}").ToArray();
            script = await RunsAsync(columns, Enumerable.Range(0, 100).Select(row => columns.Select(column => (string?)$"{row}\n{column}").ToArray()).ToList());
            Assert.Equal(2, script.Split("INSERT INTO").Length);
            // One row that is too much for one INSERT in this form.
            script = await RunsAsync(columns, [columns.Select((_, i) => (string?)(i == 0 ? new string('y', 300_000) : Lines(40, 500))).ToArray()]);
            Assert.Contains("json_extract('\"xxx", script);
        }

        // Gives the script after it has stored the same as the import, also in a file in UTF-16, where texts can be twice as long.
        private async Task<string> RunsAsync(string[] columns, List<string?[]> rows)
        {
            var spec = New("n", columns.Select(column => (column, ImportColumnType.Text)).ToArray());
            var script = "";
            foreach (var name in new[] { "a.db", "utf16.db" })
            {
                if (name != "a.db" && !_files.Names.Contains(name))
                {
                    _files.Create(name, "pragma encoding = 'UTF-16le'; create table x(a);");
                }
                var importer = new SqliteTableImporter(_files.Open(allowWrites: true), Places(), name);
                script = await importer.BuildScript(spec, rows, moreRows: false);
                await foreach (var _ in new SqliteQueryRunner(_files.Open(allowWrites: true), Places(), name).StreamQuery(script, 100))
                {
                }
                _files.Create(name, "alter table n rename to by_script");
                Assert.Equal(rows.Count, await importer.Import(spec, Rows(rows)));
                using var connection = SqliteTestFiles.Connect(_files[name]);
                Assert.Equal((long)rows.Count, SqliteTestFiles.Run(connection, $"select count(*) from n join by_script b on b.rowid = n.rowid where {string.Join(" and ", columns.Select(column => $"n.{column} = b.{column}"))}"));
                SqliteTestFiles.Run(connection, "drop table n; drop table by_script");
            }
            return script;
        }

        private async Task RunAsync(string script)
        {
            await foreach (var _ in new SqliteQueryRunner(_files.Open(allowWrites: true), Places(), "a.db").StreamQuery(script, 100))
            {
            }
        }

        // ---- What can't be done as asked ----

        [Theory]
        [InlineData("t", "The table can't be made: table \"t\" already exists. Choose another name.")]
        [InlineData("T", "The table can't be made: table \"T\" already exists. Choose another name.")]
        [InlineData("V", "The table can't be made: view \"V\" already exists. Choose another name.")]
        [InlineData("ix", "The table can't be made: there is already an index named ix. Choose another name.")]
        [InlineData("SQLite_x", "The table can't be made: object name reserved for internal use: SQLite_x. Choose another name.")]
        public async Task A_name_that_can_not_be_used(string name, string message)
        {
            var spec = New(name, ("a", ImportColumnType.Text));
            Assert.Equal(message, (await Assert.ThrowsAsync<InvalidScriptException>(() => Importer().BuildScript(spec, [], false))).Message);
            Assert.Equal(message, (await Assert.ThrowsAsync<InvalidScriptException>(() => Importer().Import(spec, Rows()))).Message);
        }

        [Fact]
        public async Task Targets_that_are_refused()
        {
            async Task RefusedAsync(string message, TableImportSpec spec)
            {
                Assert.Equal(message, (await Assert.ThrowsAsync<InvalidScriptException>(() => Importer().BuildScript(spec, [], false))).Message);
                Assert.Equal(message, (await Assert.ThrowsAsync<InvalidScriptException>(() => Importer().Import(spec, Rows()))).Message);
            }
            await RefusedAsync("The columns Id and ID have the same name for SQLite, which ignores upper and lower case.", New("n", ("Id", ImportColumnType.Text), ("ID", ImportColumnType.Text)));
            await RefusedAsync("Table t has no column named N.", Into("t", "N"));
            await RefusedAsync("Column g is generated, so its values can't be imported.", Into("t", "n", "g"));
            await RefusedAsync("Column b needs a value from the file: it is part of the primary key, and SQLite would save the rows with NULL in it.", Into("keyed", "a"));
            await RefusedAsync("f is a virtual table: SQLite's module for it keeps the rows, so a file can't be imported into it. A script can change it.", Into("f", "a"));
            await RefusedAsync("SQLite keeps the data of a virtual table in this table, so it can't be changed by hand.", Into("f_content", "c0"));
            await RefusedAsync("A SQLite file has one schema: main.", new TableImportSpec { Schema = "temp", Table = "n", Mode = TableImportMode.Create, Columns = Numbers.Columns });
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => Importer().Import(Into("v", "n"), Rows()));
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => Importer().BuildScript(Into("nosuch", "n"), [], false));

            var readOnly = new SqliteTableImporter(_files.Open(), Places(options: new SqliteOptions()), "a.db");
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => readOnly.BuildScript(Numbers, [], false));
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => readOnly.Import(Numbers, Rows()));
            // É and é are two names for SQLite.
            Assert.Equal(1, await Importer().Import(New("n", ("É", ImportColumnType.Text), ("é", ImportColumnType.Text)), Rows(["1", "2"])));
        }

        [Fact]
        public async Task Without_the_right_to_write_the_script_is_there_and_the_import_refused()
        {
            if (!OperatingSystem.IsWindows() && Environment.UserName == "root")
            {
                return;
            }
            new FileInfo(_files["a.db"]).IsReadOnly = true;
            Assert.Contains("CREATE TABLE", await Importer().BuildScript(Numbers, [], false));
            Assert.Equal(SqliteTableFill.NotWritable, (await Assert.ThrowsAsync<InvalidScriptException>(() => Importer().Import(Numbers, Rows()))).Message);
        }

        // A trigger's own insert or ignore stays one, unless a constraint of the table has a rule: OR ABORT holds for the trigger too.
        [Fact]
        public async Task A_name_with_conflict_in_it_is_no_rule()
        {
            _files.Create("b.db", """
                create table seen(v unique); insert into seen values ('a');
                create table conflict_free(v); create trigger c_i after insert on conflict_free begin insert or ignore into seen values (new.v); end;
                create table ruled(v unique on conflict ignore); create trigger r_i after insert on ruled begin insert or ignore into seen values (new.v); end;
                """);
            var importer = new SqliteTableImporter(_files.Open(allowWrites: true), Places(), "b.db");
            Assert.Equal(2, await importer.Import(Into("conflict_free", "v"), Rows(["a"], ["b"])));
            var error = await Assert.ThrowsAsync<TableImportFailedException>(() => importer.Import(Into("ruled", "v"), Rows(["c"], ["a"])));
            Assert.Equal((2, "Error 2067: UNIQUE constraint failed: seen.v"), (error.Row, error.Message));
        }

        // Decision 24 of 2.13i's plan, and its limit for the definitions.
        [Fact]
        public async Task The_guard_for_definitions_holds_here_too()
        {
            _files.Create("b.db", "create table data_protection_keys(x)");
            var importer = new SqliteTableImporter(_files.Open(allowWrites: true), Places(), "b.db");
            var error = await Assert.ThrowsAsync<SqliteFileException>(() => importer.Import(New("Saved_Connections", ("x", ImportColumnType.Text)), Rows(["1"])));
            Assert.Contains("would be taken for this app's own database", error.Message);

            var columns = Enumerable.Range(0, 1600).Select(i => ($"{i:0000}{new string('漢', 124)}", ImportColumnType.Text)).ToArray();
            Assert.Equal(SqliteSchemaLimit.ChangeTooLarge, (await Assert.ThrowsAsync<SqliteFileException>(() => importer.Import(New("n", columns), Rows()))).Message);
            Assert.Equal(["a.db", "b.db"], _files.Open().Databases());
            // As many columns as a file may have, with names of an ordinary length.
            Assert.Equal(1, await importer.Import(New("n", Enumerable.Range(0, 1600).Select(i => ($"c{i}", ImportColumnType.Integer)).ToArray()), Rows([Enumerable.Range(0, 1600).Select(i => (string?)$"{i}").ToArray()])));
        }

        // ---- What fails half-way ----

        private async Task<TableImportFailedException> FailedAsync(TableImportSpec spec, params string?[][] rows)
        {
            var before = Dump("select (select count(*) from sqlite_schema) || ' ' || (select count(*) from t) || ' ' || (select count(*) from rule) || ' ' || (select count(*) from child) || ' ' || (select count(*) from tr) || ' ' || (select count(*) from log)");
            var error = await Assert.ThrowsAsync<TableImportFailedException>(() => Importer().Import(spec, Rows(rows)));
            Assert.Equal(before, Dump("select (select count(*) from sqlite_schema) || ' ' || (select count(*) from t) || ' ' || (select count(*) from rule) || ' ' || (select count(*) from child) || ' ' || (select count(*) from tr) || ' ' || (select count(*) from log)"));
            Assert.Equal(["a.db"], _files.Names);
            return error;
        }

        [Fact]
        public async Task An_error_names_its_row_and_leaves_nothing()
        {
            var error = await FailedAsync(Numbers, ["1"], ["2"], ["x3"]);
            Assert.Equal((3, "n", "x3", "it isn't a number. Choose text for the column to keep its values as they are."), (error.Row, error.Column, error.Value, error.Message));

            error = await FailedAsync(Into("t", "id", "n"), ["2", "1"], ["1", "1"], ["3", "1"]);
            Assert.Equal((2, "Error 1555: UNIQUE constraint failed: t.id"), (error.Row, error.Message));
            error = await FailedAsync(Into("t", "s"), ["a"]);
            Assert.Equal((1, "Error 1299: NOT NULL constraint failed: t.n"), (error.Row, error.Message));
            // The table says REPLACE.
            error = await FailedAsync(Into("rule", "u"), ["b"], ["a"]);
            Assert.Equal((2, "Error 2067: UNIQUE constraint failed: rule.u"), (error.Row, error.Message));
            error = await FailedAsync(Into("child", "t"), ["1"], ["99"]);
            Assert.Equal((2, "Error 787: FOREIGN KEY constraint failed"), (error.Row, error.Message));
            error = await FailedAsync(Into("child", "later"), ["1"], ["99"], ["1"]);
            Assert.Equal((null, "Error 787: FOREIGN KEY constraint failed. The table checks this only when all rows are in, so the line isn't known"), (error.Row, error.Message));
            error = await FailedAsync(Into("tr", "v"), ["a"], ["no"]);
            Assert.Equal((2, "A trigger of the table left the row out (RAISE(IGNORE))."), (error.Row, error.Message));
            error = await FailedAsync(Into("tr", "v"), ["a"], ["back"]);
            Assert.Equal((2, "Error 1811: not this one"), (error.Row, error.Message));
        }

        [Fact]
        public async Task An_error_of_the_file_comes_after_those_of_the_rows_before_it()
        {
            static async IAsyncEnumerable<string?[]> Broken(string first)
            {
                yield return [first];
                await Task.Yield();
                throw new FormatException("line 3");
            }
            Assert.Equal("line 3", (await Assert.ThrowsAsync<FormatException>(() => Importer().Import(Numbers, Broken("1")))).Message);
            Assert.False(Exists("numbers"));
            Assert.Equal(1, (await Assert.ThrowsAsync<TableImportFailedException>(() => Importer().Import(Numbers, Broken("x")))).Row);
        }

        [Fact]
        public async Task The_servers_limits()
        {
            Assert.Contains("The disk with this server's SQLite files has less than",
                (await Assert.ThrowsAsync<SqliteFileException>(() => Importer(Places(minFree: long.MaxValue)).Import(Into("t", "n"), Rows(["1"])))).Message);

            var error = await Assert.ThrowsAsync<TableImportFailedException>(() => Importer(Places(options: new SqliteOptions { AllowWrites = true, MaxValueBytes = 1000 })).Import(Into("t", "n", "s"), Rows(["1", "a"], ["2", new string('b', 1001)])));
            Assert.Equal(2, error.Row);
            Assert.Contains("Sqlite:MaxValueBytes", error.Message);
            Assert.Equal("1", Dump("select count(*) from t"));
        }

        // The reserve is reached among the rows, or only when they are saved.
        [Theory]
        [InlineData("delete", false)]
        [InlineData("delete", true)]
        [InlineData("wal", false)]
        [InlineData("wal", true)]
        public async Task A_disk_that_fills_up_meanwhile(string journal, bool onlyAtTheEnd)
        {
            _files.Create("a.db", $"pragma journal_mode = {journal}");
            const long room = 20_000_000;
            var atTheEnd = false;
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true })
            {
                MinFreeDiskBytes = _ => 0,
                FreeDiskBytes = _ => onlyAtTheEnd ? (atTheEnd ? -1 : room) : room - _files.Names.Sum(name => new FileInfo(_files[name]).Length)
            };
            var rows = Rows(Enumerable.Repeat(new string?[] { new('a', 1000) }, onlyAtTheEnd ? 100 : 100_000), async () =>
            {
                // The import has begun and waits for these rows.
                await Task.Delay(1000);
                atTheEnd = true;
            });
            var error = await Assert.ThrowsAsync<TableImportFailedException>(() => Importer(places).Import(New("n", ("a", ImportColumnType.Text)), rows));
            Assert.Null(error.Row);
            // What is in the -wal file needs its room twice (SqliteWork.FreeBytes). How much was written between two looks at the disk decides
            // whether that is noticed first, or that the disk itself is full.
            string[] reasons = journal == "wal" && !onlyAtTheEnd
                ? ["The disk with this server's SQLite files has less than", "The file's -wal file has "]
                : ["The disk with this server's SQLite files has less than"];
            Assert.True(reasons.Any(reason => error.Message.StartsWith(reason, StringComparison.Ordinal)), error.Message);
            Assert.False(Exists("n"));
            Assert.Equal(["a.db"], _files.Names);
        }

        // The rest of the file isn't read then. CREATE TABLE is over by that time, so only the INSERT says that something is written (SetWrites).
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_full_disk_is_noticed_among_the_rows(bool isNew)
        {
            const int all = 100_000;
            var isFull = false;
            var taken = 0;
            async IAsyncEnumerable<string?[]> Taken()
            {
                while (taken < all)
                {
                    if (++taken == 5000)
                    {
                        isFull = true;
                        await Task.Delay(1000);
                    }
                    yield return ["1"];
                }
            }
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0, FreeDiskBytes = _ => isFull ? -1 : 1 };
            var error = await Assert.ThrowsAsync<TableImportFailedException>(() => Importer(places).Import(isNew ? Numbers : Into("t", "n"), Taken()));
            Assert.StartsWith("The disk with this server's SQLite files has less than", error.Message);
            Assert.InRange(taken, 5000, all - 1);
        }

        [Fact]
        public async Task SQLites_statistics_are_refused()
        {
            _files.Create("b.db", "create table t(a); create index i on t(a); insert into t values (1); analyze;");
            var importer = new SqliteTableImporter(_files.Open(allowWrites: true), Places(), "b.db");
            Assert.Equal(SqliteWork.StatisticsByHand, (await Assert.ThrowsAsync<SqliteFileException>(() => importer.Import(Into("sqlite_stat1", "tbl", "idx", "stat"), Rows(["t", "i", "1"])))).Message);
        }

        // ---- Waiting, locks and Stop ----

        [Fact]
        public async Task A_file_that_another_program_writes()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin immediate; insert into log values (1)");
            var error = await Assert.ThrowsAsync<SqliteFileException>(() => Importer().Import(Numbers, Rows(["1"])));
            Assert.Equal(raw.SQLITE_BUSY, error.SqliteErrorCode);
        }

        // The rows don't wait for locks, not even once (SqliteWork.NoWaitUntilTheEnd): the wait would be longer here than the time they may take.
        [Fact]
        public async Task A_program_that_reads_meanwhile_delays_only_the_end()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from t");
            var clock = Stopwatch.StartNew();
            var allRead = new TaskCompletionSource<TimeSpan>();
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0, WaitForLocks = TimeSpan.FromSeconds(30) };
            var import = Importer(places).Import(Numbers, Rows(Count(500_000), () =>
            {
                allRead.SetResult(clock.Elapsed);
                return Task.CompletedTask;
            }));
            Assert.InRange(await allRead.Task, TimeSpan.Zero, TimeSpan.FromSeconds(20));
            await Task.Delay(6000);
            Assert.False(import.IsCompleted);
            SqliteTestFiles.Run(other, "commit");
            Assert.Equal(500_000, await import);
        }

        [Fact]
        public async Task In_WAL_mode_a_reader_and_an_import_do_not_disturb_each_other()
        {
            _files.Create("a.db", "pragma journal_mode = wal");
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from t");
            var clock = Stopwatch.StartNew();
            Assert.Equal(100_000, await Importer().Import(Numbers, Rows(Count(100_000))));
            Assert.InRange(clock.ElapsedMilliseconds, 0, 4900);
            Assert.Equal(1L, SqliteTestFiles.Run(other, "select count(*) from t; commit"));
        }

        [Fact]
        public async Task A_program_that_does_not_stop_reading_ends_the_import()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from t");
            var error = await Assert.ThrowsAsync<TableImportFailedException>(() => Importer(savePatience: TimeSpan.Zero).Import(Numbers, Rows(["1"])));
            Assert.Null(error.Row);
            Assert.Equal("Error 5: database is locked" + SqliteErrorDescriber.LockedForWritingHint, error.Message);
            SqliteTestFiles.Run(other, "commit");
            Assert.False(Exists("numbers"));
        }

        // The rows stay in memory then, up to the limit of all SQLite queries.
        [Fact]
        public async Task A_program_that_reads_during_a_large_import_can_end_it()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from t");
            var places = Places(options: new SqliteOptions { AllowWrites = true, MaxMemoryBytes = 16 * 1024 * 1024 });
            var error = await Assert.ThrowsAsync<TableImportFailedException>(() => Importer(places).Import(New("n", ("a", ImportColumnType.Text)), Rows(Enumerable.Repeat(new string?[] { new('a', 1000) }, 30_000))));
            Assert.Null(error.Row);
            Assert.Contains("Sqlite:MaxMemoryBytes", error.Message);
            SqliteTestFiles.Run(other, "commit");
            Assert.False(Exists("n"));
        }

        [Fact]
        public async Task A_file_that_arrives_too_slowly_is_given_up()
        {
            var error = await Assert.ThrowsAsync<TableImportFailedException>(() => Importer(patience: TimeSpan.FromMilliseconds(300)).Import(Numbers, Rows(Count(1), () => Task.Delay(1500))));
            Assert.Equal(SqliteTableImporter.TookTooLongToArrive, error.Message);
            Assert.False(Exists("numbers"));
        }

        [Fact]
        public async Task An_import_waits_for_a_place_and_not_forever()
        {
            var places = Places(options: new SqliteOptions { AllowWrites = true, MaxConcurrentQueries = 1 });
            using var release = new ManualResetEventSlim();
            var other = await SqliteWork.StartAsync(places, _files.Open(allowWrites: true), "a.db", false, _ => release.Wait(), null, default);
            Assert.Equal(SqliteTableImporter.NoFreePlace, (await Assert.ThrowsAsync<InvalidScriptException>(() => Importer(places, timeout: TimeSpan.FromMilliseconds(200)).Import(Numbers, Rows(["1"])))).Message);
            var waiting = Importer(places).Import(Numbers, Rows(["1"]));
            release.Set();
            Assert.Equal(1, await waiting);
            await other.Done;
        }

        [Theory]
        [InlineData(1)]         // while it waits for the file
        [InlineData(300_000)]   // among the rows
        public async Task Stop_leaves_nothing(int rows)
        {
            using var stop = new CancellationTokenSource();
            var import = Importer().Import(Numbers, Rows(Count(rows).Concat(Endless(stop, rows)), () => Task.Delay(Timeout.Infinite, stop.Token)), stop.Token);
            if (rows == 1)
            {
                await Task.Delay(300);
                await stop.CancelAsync();
            }
            var clock = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import);
            Assert.InRange(clock.ElapsedMilliseconds, 0, 5000);
            Assert.False(Exists("numbers"));
            Assert.Equal(["a.db"], _files.Names);
        }

        // Whatever the moment: all rows are there and the import says so, or none.
        [Theory]
        [InlineData("delete")]
        [InlineData("wal")]
        public async Task Stop_at_any_moment(string journal)
        {
            _files.Create("a.db", $"pragma journal_mode = {journal}");
            var saved = 0;
            for (var delay = 0; delay < 40; delay++)
            {
                using var stop = new CancellationTokenSource();
                // From its start, and around its end.
                var import = Importer().Import(Numbers, Rows(Count(20_000), () =>
                {
                    if (delay % 2 == 1)
                    {
                        stop.CancelAfter(TimeSpan.FromMilliseconds(delay));
                    }
                    return Task.CompletedTask;
                }), stop.Token);
                if (delay % 2 == 0)
                {
                    stop.CancelAfter(delay * 4);
                }
                try
                {
                    Assert.Equal(20_000, await import);
                    saved++;
                    Assert.Equal("20000", Dump("select count(*) from numbers"));
                    _files.Create("a.db", "drop table numbers");
                }
                catch (OperationCanceledException)
                {
                    Assert.False(Exists("numbers"));
                }
            }
            Assert.InRange(saved, 0, 39);
            Assert.Equal("ok", Dump("pragma integrity_check"));
            Assert.Equal(["a.db"], _files.Names);
        }

        private static IEnumerable<string?[]> Endless(CancellationTokenSource stop, int after)
        {
            if (after == 1)
            {
                yield break;
            }
            stop.CancelAfter(100);
            while (true)
            {
                yield return ["1"];
            }
        }

        // Stop that comes while SQLite waits for a reader before it saves: nothing is saved, and the answer comes at once.
        [Fact]
        public async Task Stop_while_it_waits_to_save()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from t");
            using var stop = new CancellationTokenSource();
            var import = Importer().Import(Numbers, Rows(["1"]), stop.Token);
            await Task.Delay(1500);
            await stop.CancelAsync();
            var clock = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import);
            Assert.InRange(clock.ElapsedMilliseconds, 0, 2000);
            SqliteTestFiles.Run(other, "commit");
            Assert.False(Exists("numbers"));
        }

        // The rows are saved, and only the closing of the file takes longer than an import waits after Stop. The first time it even fails.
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
            Assert.Equal(3, await Importer(places).Import(Numbers, Rows(Count(3)), stop.Token));
            Assert.Equal("3", Dump("select count(*) from numbers"));
            // A script's text comes too, though the time is up.
            if (!closingFails)
            {
                using var again = new CancellationTokenSource(500);
                Assert.Equal(7, await SqliteWork.RunAsync(places, _files.Open(allowWrites: true), "a.db", true, _ => 7, TimeSpan.FromSeconds(45), again.Token));
            }
            await Task.Delay(1500);
        }

        // SQLite asks before it saves whether it may, so nothing is saved after Stop, also when the import no longer waits for its answer.
        // Here the disk doesn't say how much space is left, which the app asks before it lets SQLite save.
        [Fact]
        public async Task Stop_that_is_not_answered_before_it_saves()
        {
            using var stop = new CancellationTokenSource();
            using var answers = new ManualResetEventSlim(true);
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true })
            {
                MinFreeDiskBytes = _ => 0, GiveUpAfter = TimeSpan.FromMilliseconds(200),
                FreeDiskBytes = _ =>
                {
                    answers.Wait();
                    return long.MaxValue;
                }
            };
            var import = Importer(places).Import(Numbers, Rows([["1"]], () =>
            {
                answers.Reset();
                return Task.CompletedTask;
            }), stop.Token);
            await Task.Delay(1500);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import);
            answers.Set();
            // The thread ends then, and gives its place back.
            await Task.Delay(1000);
            Assert.False(Exists("numbers"));
        }

        // The table is refused before SQLite starts its module, which would hold the file's write lock for as long as it takes.
        [Theory]
        [MemberData(nameof(SqliteCompletionTests.VirtualTablesOverViews), MemberType = typeof(SqliteCompletionTests))]
        public async Task A_virtual_table_that_can_not_be_read_safely_is_not_started(string attack, string sql)
        {
            _files.Create("bad.db", sql);
            var importer = new SqliteTableImporter(_files.Open(allowWrites: true), Places(), "bad.db");
            raw.sqlite3_memory_highwater(1);

            var error = await Assert.ThrowsAsync<SqliteFileException>(() => importer.BuildScript(Into("f", "x"), [], false));
            Assert.Equal(SqliteVirtualTable.Refusal, error.Message);
            Assert.Equal(SqliteVirtualTable.Refusal, (await Assert.ThrowsAsync<SqliteFileException>(() => importer.Import(Into("f", "x"), Rows(["1"])))).Message);
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 40_000_000);
            Assert.NotEmpty(attack);
        }
    }
}

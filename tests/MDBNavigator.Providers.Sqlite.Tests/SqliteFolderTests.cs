using MDBNavigator.Providers.Abstractions;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Which files of the folder are databases, and that a name from the browser is only ever one of them.
    public sealed class SqliteFolderTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();
        private readonly SqliteTestFiles _app = new();

        public void Dispose()
        {
            _files.Dispose();
            _app.Dispose();
        }

        private void Create(string name) => _files.Create(name, "create table t(x);");

        [Fact]
        public void Only_the_databases_directly_in_the_folder_are_listed()
        {
            Create("B.db");
            Create("a.sqlite");
            Create("c.SQLITE3");
            var longest = new string('n', SqliteFolder.NameMaxLength - 3) + ".db";
            Create(longest);
            Create("x" + longest);
            foreach (var name in new[] { "x.txt", "x.db-wal", "x.db-journal" })
            {
                File.WriteAllText(_files[name], "x");
            }
            File.WriteAllBytes(_files["e.db"], []);
            File.WriteAllText(_files["t.db"], new string('a', 5000));
            Directory.CreateDirectory(_files["d.db"]);
            Directory.CreateDirectory(_files["sub"]);
            _files.Create(Path.Combine("sub", "inner.db"), "create table t(x);");

            Assert.Equal(["a.sqlite", "B.db", "c.SQLITE3", longest], _files.Open().Databases());
        }

        // SQLite reads the statistics whenever it opens a file. With 24 such columns that took 4 seconds and 1.4 GB, with 30 the list of the whole
        // folder was an error.
        [Fact]
        public void One_file_made_to_hurt_does_not_take_the_others_from_the_list()
        {
            Create("a.db");
            _files.Create("bad.db", $"create table t (x); create index i on t (x); insert into t values (1); analyze; {SqliteCompletionTests.DoublingColumns("sqlite_stat1", "tbl idx stat", 30)}");
            // Damaged in another way: the list has it, and says so when it is opened.
            _files.Create("odd.db", "create table t (x); pragma writable_schema = on; update sqlite_schema set sql = 'CREATE TABLE t (';");
            Create("z.db");
            var folder = _files.Open();
            raw.sqlite3_memory_highwater(1);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            var names = folder.Databases();

            Assert.Equal(["a.db", "odd.db", "z.db"], names.Where(name => name != "bad.db"));
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 3);
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 60_000_000);
            Assert.Equal(names.Contains("bad.db") ? null : SqliteFileConnection.TooLargeToOpenMessage, Record.Exception(() => folder.Open("bad.db").Dispose())?.Message);
        }

        // SQLite reads each definition whole, whenever a file is opened.
        [Fact]
        public void A_file_with_a_very_long_definition_is_listed_and_not_opened()
        {
            Create("a.db");
            const string comment = "create table t (x); pragma writable_schema = on; update sqlite_schema set sql = 'CREATE TABLE t (x /*' || replace(hex(zeroblob({0})), '0', 'c') || '*/)';";
            _files.Create("long.db", string.Format(comment, SqliteFileConnection.MaxDefinitionBytes));
            _files.Create("shorter.db", string.Format(comment, 4_000_000));
            var folder = _files.Open();
            raw.sqlite3_memory_highwater(1);

            Assert.Equal(["a.db", "long.db", "shorter.db"], folder.Databases());
            Assert.Equal(SqliteFileConnection.TooLongDefinitionMessage, Assert.ThrowsAny<SqliteFileException>(() => folder.Open("long.db")).Message);
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 40_000_000);
            folder.Open("shorter.db").Dispose();
        }

        [Fact]
        public void A_name_with_signs_that_mean_something_elsewhere_opens_exactly_that_file()
        {
            string[] names =
            [
                "a;Mode=ReadWriteCreate;b.db", "100%25.db", "a'b.db", "hash#q.db", " lead.db", "a=b.DB", "{a}&b.db", "file&mode=rw.db",
                "con.db", "Ünïcode ☃.db", new string('n', SqliteFolder.NameMaxLength - 3) + ".db",
            ];
            foreach (var name in names)
            {
                Create(name);
            }
            var folder = _files.Open();

            foreach (var name in names)
            {
                using var connection = folder.Open(name);
                Assert.Equal(_files[name], raw.sqlite3_db_filename(connection.Handle, "main").utf8_to_string());
            }
        }

        [Theory]
        [InlineData("../x.sqlite")]
        [InlineData(@"..\x.sqlite")]
        [InlineData("./x.sqlite")]
        [InlineData("file:x.sqlite")]
        [InlineData("X.SQLITE")]
        [InlineData("x.sqlite.")]
        [InlineData("x.sqlite ")]
        [InlineData("x.sqlite::$DATA")]
        [InlineData("x.sqlite:s.db")]
        [InlineData("x.sqlite\0")]
        [InlineData("x.sqlite\0.db")]
        [InlineData("CON")]
        [InlineData("NUL")]
        [InlineData("X~1.SQL")]
        [InlineData("dir.db")]
        [InlineData("")]
        public void A_name_that_is_not_in_the_list_finds_nothing(string name)
        {
            Create("x.sqlite");
            Directory.CreateDirectory(_files["dir.db"]);

            Assert.Throws<DatabaseObjectNotFoundException>(() => _files.Open().Open(name));
        }

        [Fact]
        public void An_absolute_name_finds_nothing()
        {
            Create("x.sqlite");
            var folder = _files.Open();

            Assert.Throws<DatabaseObjectNotFoundException>(() => folder.Open(_files["x.sqlite"]));
            Assert.Throws<DatabaseObjectNotFoundException>(() => folder.Open(@"\\?\" + _files["x.sqlite"]));
        }

        [Fact]
        public void A_link_is_neither_listed_nor_opened()
        {
            Create("inside.db");
            _app.Create("outside.db", "create table t(x);");
            if (!SqliteTestFiles.TryLink(_files["to-outside.db"], _app["outside.db"]))
            {
                return;
            }
            Assert.True(SqliteTestFiles.TryLink(_files["to-inside.db"], _files["inside.db"]));
            var folder = _files.Open();

            Assert.Equal(["inside.db"], folder.Databases());
            Assert.Throws<DatabaseObjectNotFoundException>(() => folder.Open("to-outside.db"));
            Assert.Throws<DatabaseObjectNotFoundException>(() => folder.Open("to-inside.db"));
        }

        private void AssertRefusesItsFolder(string folder)
        {
            Assert.Throws<InvalidOperationException>(() => _files.Open(folder).RefuseAppDatabase(_files["app.db"]));
            Assert.DoesNotContain(_files.Names, name => name.StartsWith(".mdbnavigator-", StringComparison.Ordinal));
        }

        [Fact]
        public void The_folder_of_the_apps_database_is_found_however_it_is_written()
        {
            Directory.CreateDirectory(_files["sub"]);

            AssertRefusesItsFolder(_files.Folder);
            AssertRefusesItsFolder(_files.Folder + Path.DirectorySeparatorChar);
            AssertRefusesItsFolder(Path.Combine(_files.Folder, "sub", ".."));
        }

        [Fact]
        public void The_folder_of_the_apps_database_is_found_through_a_link()
        {
            var link = _app["link"];
            try
            {
                Directory.CreateSymbolicLink(link, _files.Folder);
            }
            catch (IOException) when (OperatingSystem.IsWindows())
            {
                return;
            }

            AssertRefusesItsFolder(link);
            // Deleted by itself, so that deleting the folder around it can't follow it.
            Directory.Delete(link);
        }

        [Fact]
        public void A_folder_that_is_not_there_stops_the_start()
        {
            Assert.Throws<InvalidOperationException>(() => _files.Open(_files["nowhere"]));
        }

        [Fact]
        public void A_folder_that_disappears_is_an_error_that_does_not_name_it()
        {
            Directory.CreateDirectory(_files["gone"]);
            var folder = _files.Open(_files["gone"]);
            Directory.Delete(_files["gone"]);

            var error = Assert.Throws<SqliteFolderException>(() => folder.Databases());

            Assert.DoesNotContain("gone", error.Message);
            Assert.Null(error.InnerException);
        }
    }
}

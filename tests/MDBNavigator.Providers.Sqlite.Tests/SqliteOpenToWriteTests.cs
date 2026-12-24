using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // A file that may be changed (Sqlite:AllowWrites) has the same locks as a read-only one, but for the changes in the file itself.
    public sealed class SqliteOpenToWriteTests : IDisposable
    {
        private const string Wal = "pragma journal_mode=wal; create table t(x); insert into t values(1);";

        private readonly SqliteTestFiles _files = new();

        public void Dispose()
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_files.Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            foreach (var file in new DirectoryInfo(_files.Folder).EnumerateFiles())
            {
                file.IsReadOnly = false;
            }
            _files.Dispose();
        }

        private SqliteConnection OpenToWrite(string name) => _files.Open(allowWrites: true).Open(name, write: true, out _);

        private object? Read(string name)
        {
            using var connection = _files.Open(allowWrites: true).Open(name);
            return SqliteTestFiles.Run(connection, "select count(*) from t;");
        }

        private static bool IsReadOnly(SqliteConnection connection) => raw.sqlite3_db_readonly(connection.Handle, "main") == 1;

        [Fact]
        public void A_change_is_saved_and_only_the_file_is_left()
        {
            _files.Create("plain.db", "create table t(x);");
            _files.Create("w.db", Wal);
            foreach (var name in new[] { "plain.db", "w.db" })
            {
                using (var connection = OpenToWrite(name))
                {
                    SqliteTestFiles.Run(connection, "insert into t values (2), (3);");
                }
                Assert.Equal(name == "w.db" ? 3L : 2L, Read(name));
            }
            Assert.Equal(["plain.db", "w.db"], _files.Names);
        }

        [Fact]
        public void Only_where_it_is_allowed_and_only_for_who_asks_for_it()
        {
            _files.Create("a.db", "create table t(x);");
            Assert.Throws<InvalidOperationException>(() => _files.Open().Open("a.db", write: true, out _));
            using var connection = _files.Open(allowWrites: true).Open("a.db");
            Assert.True(IsReadOnly(connection));
        }

        [Fact]
        public void No_file_is_ever_made()
        {
            Assert.Throws<DatabaseObjectNotFoundException>(() => OpenToWrite("nosuch.db"));
            Assert.Equal(14, Assert.Throws<SqliteFileException>(() => SqliteFileConnection.OpenToWrite(_files["nosuch.db"], SqliteTestFiles.AppTables, out _)).SqliteErrorCode);
            Assert.Empty(_files.Names);
        }

        [Fact]
        public void The_apps_own_database_is_not_opened_and_nothing_is_made_next_to_it()
        {
            _files.Create("own.db", "pragma journal_mode=wal;" + SqliteTestFiles.AppSchema);
            Assert.Throws<DatabaseObjectNotFoundException>(() => OpenToWrite("own.db"));
            Assert.Equal(["own.db"], _files.Names);
        }

        [Theory]
        [InlineData("attach '{0}' as other")]
        [InlineData("attach 'file:{0}?mode=rwc' as other")]
        [InlineData("attach ':memory:' as other")]
        [InlineData("vacuum")]
        [InlineData("vacuum into '{0}'")]
        [InlineData("create virtual table v using fts5(a)")]
        [InlineData("pragma journal_mode=wal")]
        [InlineData("pragma main.journal_mode=off")]
        [InlineData("pragma locking_mode=exclusive")]
        [InlineData("pragma wal_checkpoint")]
        [InlineData("pragma auto_vacuum=1")]
        [InlineData("pragma encoding='UTF-16'")]
        [InlineData("pragma page_size=1024")]
        [InlineData("pragma schema_version=9")]
        [InlineData("pragma writable_schema=on")]
        [InlineData("pragma synchronous=off")]
        [InlineData("pragma ignore_check_constraints=on")]
        [InlineData("pragma temp_store_directory='x'")]
        [InlineData("pragma data_store_directory='x'")]
        [InlineData("pragma hard_heap_limit=1")]
        [InlineData("pragma cache_size=1")]
        [InlineData("pragma database_list")]
        [InlineData("pragma trusted_schema=1")]
        [InlineData("pragma optimize")]
        [InlineData("insert into sqlite_schema values ('table', 'x', 'x', 0, 'create table x(a)')", 1)]
        [InlineData("update sqlite_schema set sql = 'x'", 1)]
        [InlineData("insert into f5_data values (99, 'x')", 1)]
        [InlineData("select load_extension('x')", 1)]
        [InlineData("select writefile('{0}', 'x')", 1)]
        [InlineData("select fts3_tokenizer('simple', x'00')", 1)]
        // In what the file keeps, where a later query would run it.
        [InlineData("create trigger r after insert on t begin select load_extension('x'); end; insert into t values (5)", 1)]
        [InlineData("create view v as select writefile('{0}', 'x'); select * from v", 1)]
        public void What_leads_out_of_the_file_or_changes_how_it_is_kept_is_refused(string sql, int code = 23)
        {
            _files.Create("a.db", "create table t(x); insert into t values(1); create virtual table f5 using fts5(a);");
            using (var connection = OpenToWrite("a.db"))
            {
                Assert.Equal(code, Assert.Throws<SqliteException>(() => SqliteTestFiles.Run(connection, string.Format(sql, _files["outside.db"].Replace('\\', '/')))).SqliteErrorCode);
            }
            Assert.Equal(["a.db"], _files.Names);
        }

        [Theory]
        [InlineData("create table n(a); create index i on n(a); insert into n values (1); alter table n add column b; drop table n; analyze; reindex")]
        [InlineData("insert into f5 values ('new'); delete from f5; insert into f5(f5) values ('rebuild'); drop table f5")]
        [InlineData("pragma foreign_keys=off; pragma defer_foreign_keys=on; pragma user_version=7; pragma application_id=8")]
        [InlineData("create trigger r after insert on t begin update t set x = upper(new.x) where rowid = new.rowid; end; insert into t values ('a')")]
        [InlineData("create table g(a, b as (replace(a, 'x', 'y'))); create index ig on g(b); insert into g(a) values ('x')")]
        public void What_changes_the_file_itself_is_allowed(string sql)
        {
            _files.Create("a.db", "create table t(x); create virtual table f5 using fts5(a); insert into f5 values ('hello');");
            using (var connection = OpenToWrite("a.db"))
            {
                SqliteTestFiles.Run(connection, sql);
                Assert.Equal("ok", SqliteTestFiles.Run(connection, "pragma integrity_check"));
            }
            Assert.Equal(["a.db"], _files.Names);
        }

        // Left by a program that was stopped in the middle; this app is one too.
        [Fact]
        public void A_file_left_in_the_middle_of_a_change_is_put_in_order_by_the_first_who_opens_it()
        {
            using (var other = SqliteTestFiles.Connect(_files["source"]))
            {
                SqliteTestFiles.Run(other, Wal);
                _files.Copy("source", "w.db", "", "-wal");
                _files.Copy("source", "w2.db", "", "-wal");
            }
            File.Delete(_files["source"]);
            using (var other = SqliteTestFiles.Connect(_files["source"]))
            {
                SqliteTestFiles.Run(other, "create table t(x); insert into t with recursive r(x) as (select 1 union all select x + 1 from r where x < 2000) select printf('%.200c', 'a') from r;");
                SqliteTestFiles.Run(other, "pragma cache_size=5; begin; update t set x = printf('%.200c', 'b'); insert into t values (1);");
                _files.Copy("source", "hot.db", "", "-journal");
                _files.Copy("source", "hot2.db", "", "-journal");
            }
            File.Delete(_files["source"]);

            Assert.Equal(1L, Read("w.db"));
            Assert.Equal(2000L, Read("hot.db"));
            using (var connection = OpenToWrite("w2.db"))
            {
                Assert.Equal(1L, SqliteTestFiles.Run(connection, "select count(*) from t"));
            }
            using (var connection = OpenToWrite("hot2.db"))
            {
                Assert.Equal(2000L, SqliteTestFiles.Run(connection, "select count(*) from t where x like 'a%'"));
            }
            Assert.Equal(["hot.db", "hot2.db", "w.db", "w2.db"], _files.Names);
        }

        [Fact]
        public void A_file_that_the_apps_user_may_not_write_can_be_read()
        {
            _files.Create("plain.db", "create table t(x);");
            _files.Create("w.db", Wal);
            foreach (var name in _files.Names)
            {
                new FileInfo(_files[name]).IsReadOnly = true;
                Assert.False(_files.Open(allowWrites: true).CanWrite(name));
                using var connection = OpenToWrite(name);
                Assert.True(IsReadOnly(connection));
                Assert.NotNull(SqliteTestFiles.Run(connection, "select count(*) from t"));
                Assert.Equal(8, Assert.Throws<SqliteException>(() => SqliteTestFiles.Run(connection, "insert into t values (1)")).SqliteExtendedErrorCode);
            }
            Assert.Equal(["plain.db", "w.db"], _files.Names);
        }

        // Only on Linux and not as root: see SqliteFilesNextToItTests.
        [Fact]
        public void In_a_folder_that_the_apps_user_may_not_write_files_can_be_read()
        {
            _files.Create("plain.db", "create table t(x); insert into t values (1);");
            _files.Create("w.db", Wal);
            if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            {
                return;
            }
            File.SetUnixFileMode(_files.Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var describer = new SqliteErrorDescriber(allowWrites: true);
            foreach (var name in new[] { "plain.db", "w.db" })
            {
                using var connection = OpenToWrite(name);
                Assert.Equal(1L, SqliteTestFiles.Run(connection, "select count(*) from t"));
                var error = SqliteFileException.From(Assert.Throws<SqliteException>(() => SqliteTestFiles.Run(connection, "insert into t values (1)")));
                Assert.EndsWith(SqliteErrorDescriber.NotWritableHint, describer.Describe(error));
            }
        }
    }
}

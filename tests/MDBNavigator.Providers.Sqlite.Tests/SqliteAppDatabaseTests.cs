using MDBNavigator.Providers.Abstractions;
using System.Data;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // The app's own database has the accounts and the saved connections in it: it must not be shown, however it got into the folder.
    public sealed class SqliteAppDatabaseTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();
        private readonly SqliteTestFiles _app = new();

        public SqliteAppDatabaseTests()
        {
            _files.Create("mine.db", "create table t(x);");
        }

        public void Dispose()
        {
            _files.Dispose();
            _app.Dispose();
        }

        private void AssertHidden(string name)
        {
            var folder = _files.Open();
            Assert.Equal(["mine.db"], folder.Databases());
            AssertRefused(folder, name);
        }

        private static void AssertRefused(SqliteFolder folder, string name)
            => Assert.Equal($"There is no database \"{name}\" in the server's folder for SQLite files.",
                Assert.Throws<DatabaseObjectNotFoundException>(() => folder.Open(name)).Message);

        [Theory]
        [InlineData(SqliteTestFiles.AppSchema)]
        [InlineData("pragma journal_mode=wal; " + SqliteTestFiles.AppSchema)]
        [InlineData("create table Saved_Connections(x); create table DATA_PROTECTION_KEYS(x); create table other(x);")]
        public void A_copy_is_neither_listed_nor_opened(string schema)
        {
            _files.Create("backup.db", schema);
            AssertHidden("backup.db");
        }

        [Fact]
        public void A_hard_link_is_neither_listed_nor_opened()
        {
            _app.Create("app.db", "pragma journal_mode=wal; " + SqliteTestFiles.AppSchema);
            SqliteTestFiles.HardLink(_files["hard.db"], _app["app.db"]);
            AssertHidden("hard.db");
        }

        // The app has just made its tables, and they are still in the -wal file next to the app's own name for the file. Through the
        // other name nobody sees them. Once SQLite has moved them into the file, it is refused.
        [Fact]
        public void A_hard_link_shows_nothing_before_the_tables_are_in_the_file()
        {
            using var app = SqliteTestFiles.Connect(_app["app.db"]);
            SqliteTestFiles.Run(app, "pragma journal_mode=wal;");
            SqliteTestFiles.Run(app, SqliteTestFiles.AppSchema);
            SqliteTestFiles.HardLink(_files["hard.db"], _app["app.db"]);

            var folder = _files.Open();
            using (var early = folder.Open("hard.db"))
            {
                Assert.Equal(0L, SqliteTestFiles.Run(early, "select count(*) from sqlite_schema;"));
            }

            SqliteTestFiles.Run(app, "pragma wal_checkpoint(truncate);");
            AssertHidden("hard.db");
        }

        // The list doesn't look into a -wal file; opening does.
        [Fact]
        public void A_copy_with_its_tables_still_in_the_wal_file_is_not_opened()
        {
            using var app = SqliteTestFiles.Connect(_app["app.db"]);
            SqliteTestFiles.Run(app, "pragma journal_mode=wal;");
            SqliteTestFiles.Run(app, SqliteTestFiles.AppSchema);
            foreach (var ending in new[] { "", "-wal", "-shm" })
            {
                // Not File.Copy: Windows refuses it for the -shm file while it is locked.
                using var source = new FileStream(_app["app.db"] + ending, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var copy = File.Create(_files["copy.db"] + ending);
                if (ending != "-shm") source.CopyTo(copy); else copy.SetLength(source.Length);
            }
            AssertRefused(_files.Open(), "copy.db");
        }

        // Somebody replaced the file with a link after the folder was read: the check looks into what was really opened.
        [Fact]
        public void A_link_that_was_not_there_when_the_folder_was_read_is_not_opened()
        {
            _app.Create("app.db", "pragma journal_mode=wal; " + SqliteTestFiles.AppSchema);
            if (SqliteTestFiles.TryLink(_files["link.db"], _app["app.db"]))
            {
                Assert.Throws<DatabaseObjectNotFoundException>(() => SqliteFileConnection.Open(_files["link.db"], SqliteTestFiles.AppTables));
            }
        }

        [Fact]
        public void One_of_the_two_tables_is_a_users_own_file()
        {
            _files.Create("other.db", "create table saved_connections(x);");
            Assert.Equal(["mine.db", "other.db"], _files.Open().Databases());
            _files.Open().Open("other.db").Dispose();
        }

        [Fact]
        public void A_connection_opened_again_is_checked_again()
        {
            using var connection = _files.Open().Open("mine.db");
            connection.Close();
            _files.Create("mine.db", SqliteTestFiles.AppSchema);
            Assert.Throws<DatabaseObjectNotFoundException>(connection.Open);
            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        [Fact]
        public void The_app_does_not_start_when_its_database_is_a_link_into_the_folder()
        {
            _files.Create("target.db", SqliteTestFiles.AppSchema);
            if (!SqliteTestFiles.TryLink(_app["app.db"], _files["target.db"]))
            {
                return;
            }
            Assert.Contains("holds the app's own database (app.db)",
                Assert.Throws<InvalidOperationException>(() => _files.Open().RefuseAppDatabase(_app["app.db"])).Message);

            // Before the first start the link leads to a file that SQLite would make in the folder.
            Assert.True(SqliteTestFiles.TryLink(_app["new.db"], _files["later.db"]));
            Assert.Throws<InvalidOperationException>(() => _files.Open().RefuseAppDatabase(_app["new.db"]));
            Assert.Equal(["mine.db", "target.db"], _files.Names);
        }

        [Fact]
        public void The_app_starts_with_its_database_elsewhere()
        {
            _app.Create("app.db", SqliteTestFiles.AppSchema);
            _files.Open().RefuseAppDatabase(_app["app.db"]);
            _files.Open().RefuseAppDatabase(_app["not-yet.db"]);
            _files.Open().RefuseAppDatabase(Path.Combine(_app["not-yet"], "app.db"));
            Assert.Equal(["app.db"], _app.Names);
        }
    }
}

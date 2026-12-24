using Microsoft.Data.Sqlite;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // What SQLite keeps next to a file (-wal, -shm, -journal) decides how it may be opened, and the app must leave none behind.
    public sealed class SqliteFilesNextToItTests : IDisposable
    {
        private const string Wal = "pragma journal_mode=wal; create table t(x); insert into t values(1);";

        private readonly SqliteTestFiles _files = new();

        // Removes the write right of a test first, or the folder couldn't be deleted.
        public void Dispose()
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_files.Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            _files.Dispose();
        }

        // 0555. False on Windows, and for root, whom no right stops: the test then ends early. CI runs on Linux as another user.
        private bool TryMakeReadOnly()
        {
            if (OperatingSystem.IsWindows())
            {
                return false;
            }
            File.SetUnixFileMode(_files.Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead
                | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            return !Environment.IsPrivilegedProcess;
        }

        private object? Count(string name)
        {
            using var connection = _files.Open().Open(name);
            return SqliteTestFiles.Run(connection, "select count(*) from t;");
        }

        // A changed file and the journal of a change that never finished.
        private void CreateHotJournal(string name)
        {
            using var connection = SqliteTestFiles.Connect(_files["source"]);
            SqliteTestFiles.Run(connection, "pragma synchronous=off; create table t(x); insert into t with recursive r(x) as (select 1 union all select x + 1 from r where x < 2000) select printf('%.200c', 'a') from r;");
            SqliteTestFiles.Run(connection, "pragma cache_size=5; begin; update t set x = printf('%.200c', 'b');");
            _files.Copy("source", name, "", "-journal");
            SqliteTestFiles.Run(connection, "rollback;");
        }

        [Fact]
        public void A_closed_file_in_wal_mode_is_read_and_nothing_is_left_next_to_it()
        {
            _files.Create("w.db", Wal);
            Assert.Equal(["w.db"], _files.Open().Databases());
            Assert.Equal(1L, Count("w.db"));
            Assert.Equal(["w.db"], _files.Names);
        }

        [Fact]
        public void A_file_in_wal_mode_that_is_open_elsewhere_is_read_with_its_newest_rows()
        {
            using var other = SqliteTestFiles.Connect(_files["w.db"]);
            SqliteTestFiles.Run(other, Wal);
            Assert.Equal(1L, Count("w.db"));
            SqliteTestFiles.Run(other, "insert into t values(2);");
            Assert.Equal(2L, Count("w.db"));
            Assert.Equal(["w.db", "w.db-shm", "w.db-wal"], _files.Names);
        }

        [Fact]
        public void A_wal_file_without_its_shm_file_is_refused_and_none_is_made()
        {
            using (var other = SqliteTestFiles.Connect(_files["source"]))
            {
                SqliteTestFiles.Run(other, Wal);
                _files.Copy("source", "w.db", "", "-wal");
            }
            var error = Assert.Throws<SqliteFileException>(() => _files.Open().Open("w.db"));
            Assert.Equal(14, error.SqliteErrorCode);
            Assert.Equal(SqliteFileConnection.MissingShmMessage, error.Message);
            Assert.Equal(["source", "w.db", "w.db-wal"], _files.Names);
        }

        [Fact]
        public void The_journal_of_an_unfinished_change_is_an_error_and_stays()
        {
            CreateHotJournal("hot.db");
            Assert.Equal(776, Assert.Throws<SqliteFileException>(() => _files.Open().Open("hot.db")).SqliteExtendedErrorCode);
            Assert.Equal(["hot.db", "hot.db-journal", "source"], _files.Names);
        }

        [Fact]
        public void In_a_folder_without_the_right_to_write_all_of_it_is_the_same()
        {
            _files.Create("w.db", Wal);
            _files.Create("plain.db", "create table t(x);");
            CreateHotJournal("hot.db");
            // A file in WAL mode with such a journal: whatever wrote it, the file alone may be half changed.
            _files.Copy("w.db", "both.db", "");
            File.Copy(_files["hot.db-journal"], _files["both.db-journal"]);
            if (!TryMakeReadOnly())
            {
                return;
            }
            Assert.Equal(1L, Count("w.db"));
            Assert.Equal(0L, Count("plain.db"));
            Assert.Equal(776, Assert.Throws<SqliteFileException>(() => _files.Open().Open("hot.db")).SqliteExtendedErrorCode);
            Assert.Equal(776, Assert.Throws<SqliteFileException>(() => _files.Open().Open("both.db")).SqliteExtendedErrorCode);
        }
    }
}

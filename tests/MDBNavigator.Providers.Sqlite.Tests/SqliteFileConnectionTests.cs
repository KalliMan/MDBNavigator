using Microsoft.Data.Sqlite;
using System.Diagnostics;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // The locks of a connection (docs/specs/sqlite.md, decision 12), and what counts as a database.
    public sealed class SqliteFileConnectionTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();

        public SqliteFileConnectionTests()
        {
            _files.Create("a.db", """
                create table t(x);
                insert into t values (1);
                create virtual table f5 using fts5(body);
                create virtual table f4 using fts4(body);
                insert into f5 values ('hello');
                insert into f4 values ('hello');
                """);
        }

        public void Dispose() => _files.Dispose();

        private SqliteConnection Open() => _files.Open().Open("a.db");

        private static int Refusal(SqliteConnection connection, string sql)
            => Assert.Throws<SqliteException>(() =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                // Disposing the reader, and so ExecuteNonQuery and ExecuteScalar, runs the remaining statements and swallows their
                // errors. NextResult throws them.
                using var reader = command.ExecuteReader();
                while (reader.NextResult())
                {
                }
            }).SqliteErrorCode;

        // The paths in the statements are in the folder, so a file that one of them made would show.
        private string Outside => _files["outside.db"].Replace('\\', '/');

        [Theory]
        [InlineData("attach '{0}' as other")]
        [InlineData("attach 'file:{0}?mode=rw' as other")]
        [InlineData("attach '' as other")]
        [InlineData("attach ':memory:' as other")]
        [InlineData("select 1; attach '{0}' as other")]
        [InlineData("explain attach '{0}' as other")]
        [InlineData("detach main")]
        [InlineData("vacuum")]
        [InlineData("vacuum into '{0}'")]
        public void Attaching_and_vacuum_are_refused(string sql)
        {
            var before = _files.Names;
            using var connection = Open();

            Assert.Equal(23, Refusal(connection, string.Format(sql, Outside)));
            Assert.Equal(before, _files.Names);
        }

        [Theory]
        [InlineData("pragma writable_schema=on")]
        [InlineData("pragma database_list")]
        [InlineData("pragma main.database_list")]
        [InlineData("pragma \"Database_List\"")]
        [InlineData("pragma temp_store_directory")]
        [InlineData("pragma [temp_store_directory]='x'")]
        [InlineData("pragma data_store_directory='x'")]
        [InlineData("pragma soft_heap_limit=1")]
        [InlineData("pragma hard_heap_limit=1")]
        [InlineData("pragma cache_size=1")]
        [InlineData("pragma mmap_size=1")]
        [InlineData("pragma temp_store=2")]
        [InlineData("pragma threads=8")]
        [InlineData("pragma max_page_count=5")]
        [InlineData("pragma busy_timeout=1")]
        [InlineData("pragma query_only=0")]
        [InlineData("pragma foreign_keys=off")]
        [InlineData("pragma journal_mode=wal")]
        [InlineData("pragma locking_mode=exclusive")]
        [InlineData("pragma trusted_schema=1")]
        [InlineData("pragma user_version=5")]
        [InlineData("pragma optimize")]
        [InlineData("pragma nosuch")]
        [InlineData("select * from pragma_database_list")]
        [InlineData("explain pragma temp_store_directory='x'")]
        public void A_pragma_that_is_not_on_the_list_is_refused(string sql)
        {
            using var connection = Open();

            Assert.Equal(23, Refusal(connection, sql));
        }

        [Theory]
        [InlineData("select load_extension('x')", 1)]
        [InlineData("select readfile('x')", 1)]
        [InlineData("select edit('x')", 1)]
        [InlineData("select fts3_tokenizer('simple', x'00')", 1)]
        [InlineData("insert into t values (2)", 8)]
        public void What_reaches_a_file_or_writes_is_refused(string sql, int code)
        {
            using var connection = Open();

            Assert.Equal(code, Refusal(connection, sql));
        }

        [Theory]
        [InlineData("pragma table_info(t)")]
        [InlineData("pragma integrity_check")]
        [InlineData("pragma journal_mode")]
        [InlineData("pragma user_version")]
        [InlineData("select name from pragma_table_xinfo('t')")]
        [InlineData("create temp table w(x); insert into w values (1); select x from w")]
        [InlineData("select * from f5 where f5 match 'hello'")]
        [InlineData("select * from f4 where f4 match 'hello'")]
        public void What_only_reads_is_allowed(string sql)
        {
            using var connection = Open();

            Assert.NotNull(SqliteTestFiles.Run(connection, sql));
        }

        [Fact]
        public void Foreign_keys_are_checked_and_the_driver_gets_the_schema_of_a_result()
        {
            using var connection = Open();

            Assert.Equal(1L, SqliteTestFiles.Run(connection, "pragma foreign_keys"));
            using var command = connection.CreateCommand();
            command.CommandText = "select x from t";
            using var reader = command.ExecuteReader();
            Assert.NotNull(reader.GetSchemaTable());
        }

        [Fact]
        public void A_connection_opened_again_has_its_locks_again()
        {
            using var connection = Open();
            connection.Close();
            connection.Open();

            Assert.Equal(23, Refusal(connection, $"attach '{Outside}' as other"));
        }

        // SQLite calls the authorizer from native code for as long as the connection lives.
        [Fact]
        public void The_authorizer_outlives_the_garbage_collector()
        {
            using var connection = Open();
            for (var i = 0; i < 20; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.Equal(23, Refusal(connection, $"attach '{Outside}' as other"));
        }

        private bool IsOffered(string name) => SqliteFileConnection.IsOffered(_files[name], SqliteTestFiles.AppTables);

        [Fact]
        public void A_file_that_is_no_database_is_not_offered()
        {
            File.WriteAllText(_files["text.db"], new string('a', 5000));
            File.WriteAllBytes(_files["header.db"], "SQLite format 3\0"u8.ToArray());

            Assert.False(IsOffered("text.db"));
            Assert.False(IsOffered("header.db"));
            Assert.True(IsOffered("a.db"));
        }

        [Fact]
        public void A_damaged_file_is_offered()
        {
            var bytes = File.ReadAllBytes(_files["a.db"]);
            Array.Fill(bytes, (byte)0xFF, 100, 4096 - 100);
            File.WriteAllBytes(_files["damaged.db"], bytes);

            Assert.True(IsOffered("damaged.db"));
        }

        [Fact]
        public void A_locked_file_is_offered_at_once_and_opening_it_waits_five_seconds()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin exclusive");

            var timer = Stopwatch.StartNew();
            Assert.True(IsOffered("a.db"));
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(1));

            timer.Restart();
            Assert.Equal(5, Assert.Throws<SqliteFileException>(() => _files.Open().Open("a.db")).SqliteErrorCode);
            Assert.InRange(timer.Elapsed, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(15));
        }

        // The separator of a path is the system's, so each case runs where it is one.
        [Fact]
        public void Every_part_of_a_file_uri_is_escaped()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal("file:///C%3A/x/a%23b.db", SqliteFileConnection.FileUri(@"C:\x\a#b.db"));
                Assert.Equal("file:////srv/share/a.db", SqliteFileConnection.FileUri(@"\\srv\share\a.db"));
            }
            else
            {
                Assert.Equal("file:///data/a%3Fb.db", SqliteFileConnection.FileUri("/data/a?b.db"));
            }
        }
    }
}

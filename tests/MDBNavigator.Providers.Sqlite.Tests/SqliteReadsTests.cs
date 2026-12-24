using Microsoft.Data.Sqlite;
using System.Diagnostics;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public sealed class SqliteReadsTests : IDisposable
    {
        private const string Endless = "with recursive n(i) as (select 1 union all select i + 1 from n) select count(*) from n;";

        private readonly SqliteTestFiles _files = new();
        private readonly SqliteConnection _connection;

        public SqliteReadsTests()
        {
            _files.Create("a.db", "create table t (x);");
            _connection = _files.Open().Open("a.db");
        }

        public void Dispose()
        {
            _connection.Dispose();
            _files.Dispose();
        }

        private static object? Endlessly(SqliteConnection connection) => SqliteTestFiles.Run(connection, Endless);

        [Fact]
        public async Task A_read_ends_at_its_time_limit_and_the_connection_goes_on()
        {
            var error = await Assert.ThrowsAsync<SqliteFileException>(() => SqliteReads.Run(_connection, Endlessly, default, TimeSpan.FromSeconds(0.2)));

            Assert.Equal("Reading the file's tables took longer than 0.2 seconds (reading, or waiting for a program that has the file locked), so it was stopped.", error.Message);
            Assert.Equal("t", await SqliteReads.Run(_connection, connection => SqliteTestFiles.Run(connection, "select name from sqlite_schema;"), default));
        }

        // A handler left on the connection would end every later statement, its time being up.
        [Fact]
        public async Task The_limit_is_gone_when_the_read_is_over()
        {
            await SqliteReads.Run(_connection, _ => 0, default, TimeSpan.FromMilliseconds(5));
            await Task.Delay(50);

            Assert.Equal(100_000L, SqliteTestFiles.Run(_connection,
                "with recursive n(i) as (select 1 union all select i + 1 from n where i < 100000) select count(*) from n;"));
        }

        [Fact]
        public async Task A_read_ends_after_five_seconds_when_no_limit_is_given()
        {
            var clock = Stopwatch.StartNew();
            // Given up on by the test itself, in case no limit ends it.
            using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var error = await Assert.ThrowsAsync<SqliteFileException>(() => SqliteReads.Run(_connection, Endlessly, giveUp.Token));

            Assert.StartsWith("Reading the file's tables took longer than 5 seconds (", error.Message);
            Assert.InRange(clock.Elapsed.TotalSeconds, 4.5, 20);
        }

        // With no time at all, each script that reads the catalog is stopped, if its reads go through SqliteReads.
        [Fact]
        public async Task The_scripts_read_the_catalog_with_the_limit()
        {
            _files.Create("b.db", string.Concat(Enumerable.Range(1, 200).Select(i => $"create table t{i} (a references t1);"))
                + "create view v as select 1;");
            using var connection = _files.Open().Open("b.db");
            var scripts = new SqliteScriptGenerator(connection, null, TimeSpan.Zero);

            foreach (var script in new Func<Task<string>>[]
            {
                () => scripts.GetCreateTableScript("main", "t200"),
                () => scripts.GetInsertTableScript("main", "t200"),
                () => scripts.GetViewDefinition("main", "v"),
                () => Task.FromResult(scripts.GetDropTableScript("main", "t200"))
            })
            {
                var error = await Assert.ThrowsAsync<SqliteFileException>(script);
                Assert.StartsWith("Reading the file's tables took longer than 0 seconds", error.Message);
            }
        }

        // The interrupt comes while no statement runs, and SQLite forgets it.
        [Fact]
        public async Task A_request_that_is_dropped_between_two_statements_ends_the_next_one()
        {
            using var dropped = new CancellationTokenSource();
            var clock = Stopwatch.StartNew();

            await Assert.ThrowsAsync<OperationCanceledException>(() => SqliteReads.Run(_connection, connection =>
            {
                dropped.Cancel();
                return Endlessly(connection);
            }, dropped.Token, TimeSpan.FromSeconds(20)));

            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 10);
        }
    }
}

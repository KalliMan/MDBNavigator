using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.PostgreSQL;
using Npgsql;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static MDBNavigator.API.Tests.Infrastructure.MySqlCopyServer;

namespace MDBNavigator.API.Tests
{
    // A table copied from MySQL and from MariaDB to PostgreSQL, and its review, through the endpoints and the hub. The other target, and
    // what stops such a copy, is in ToSqlServerCopyTests; what each half does by itself in MySqlTransferReaderTests and
    // PostgresTransferWriterTests.
    public abstract class MySqlToPostgresCopyTests : IAsyncLifetime
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);

        private readonly MySqlServerFixture _fixture;
        private readonly MySqlCopyServer _server;
        // The source's database and the target's schema.
        private readonly string _name = $"cross_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _source = "";
        private string _postgres = "";

        protected MySqlToPostgresCopyTests(MySqlServerFixture fixture)
        {
            _fixture = fixture;
            _server = new MySqlCopyServer(fixture.Host, fixture.Port, fixture.IsMariaDb);
        }

        public async Task InitializeAsync()
        {
            await _server.ExecAsync("", $"CREATE DATABASE {_name} CHARACTER SET utf8mb4");
            await PostgresAsync($"create schema {_name}");
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _source = await _fixture.ConnectAsync(_session);
            _postgres = await _session.ConnectAsync();
            _hub = await _session.ListenAsync();
        }

        public async Task DisposeAsync()
        {
            await _hub.DisposeAsync();
            _session.Dispose();
            await _server.ExecAsync("", $"DROP DATABASE {_name}");
            await PostgresAsync($"drop schema {_name} cascade");
        }

        // ---- Helpers ----

        private ConnectionSettings PostgresSettings => new()
        {
            ServerType = ServerType.PostgreSQL, ServerName = _fixture.App.PgHost, Port = _fixture.App.PgPort,
            UserName = AppFixture.PgUser, Password = AppFixture.PgPassword, DatabaseName = AppFixture.Database
        };

        // In the test's schema.
        private async Task PostgresAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = _fixture.App.PgHost, Port = _fixture.App.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword,
                Database = AppFixture.Database, SearchPath = _name, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        // A table's rows in shared texts, by the reading half of its server, ordered by the first column.
        private async Task<List<string?[]>> RowsAsync(bool isTarget, string table)
        {
            await using var client = isTarget
                ? await new PostgresProvider().ConnectAsync(PostgresSettings, [IPAddress.Loopback], AppFixture.Database)
                : await _server.ConnectAsync(new Place(_server, _name, table));
            await using var source = await client.TransferReader.Open(_name, table);
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                rows.Add(row);
            }
            return [.. rows.OrderBy(row => int.Parse(row[0]!))];
        }

        private Dictionary<string, object?> Body(string table, string mode) => new()
        {
            ["sourceConnectionId"] = _source, ["sourceDatabase"] = _name, ["sourceSchema"] = _name, ["sourceTable"] = table,
            ["targetConnectionId"] = _postgres, ["targetDatabase"] = AppFixture.Database, ["targetSchema"] = _name, ["targetTable"] = table, ["mode"] = mode
        };

        private async Task<JsonElement> ReviewAsync(string table, string mode = "Create")
            => await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", Body(table, mode)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

        private async Task CompletedAsync(string table, string mode = "Create")
        {
            var copyId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/tableCopy", new Dictionary<string, object?>(Body(table, mode)) { ["copyId"] = copyId }).ShouldBeAsync(HttpStatusCode.Accepted);
            var finished = await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);
            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
        }

        private static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

        private static JsonElement Column(JsonElement review, string name) => review.GetProperty("columns").EnumerateArray().Single(column => Text(column, "name") == name);

        // "Loss: The sentence."
        private static string[] Remarks(JsonElement element) => [.. element.GetProperty("remarks").EnumerateArray().Select(remark => $"{Text(remark, "weight")}: {Text(remark, "text")}")];

        // ---- Tests ----

        [Fact]
        public async Task A_table_with_every_type_arrives_as_it_was_and_as_the_review_said()
        {
            await _server.ExecAsync(_name, MySqlAllTypes.CreateSql(_server.IsMariaDb));
            var expected = await RowsAsync(isTarget: false, "all_types");

            var review = await ReviewAsync("all_types");
            await CompletedAsync("all_types");

            Assert.Equal(4, expected.Count);
            Assert.Equal(expected, await RowsAsync(isTarget: true, "all_types"));
            Assert.Null(Text(review, "blocker"));
            Assert.Equal(["bigint", .. MySqlAllTypes.Of(_server.IsMariaDb).Select(type => type.Postgres), "integer"], review.GetProperty("columns").Strings("targetType"));
            // The script makes the same table.
            await PostgresAsync($"drop table all_types; {Text(review, "script")}");
        }

        // The source is a deleted row ahead. The new table goes on after the highest row it has. Only numeric has room for a
        // bigint unsigned, and PostgreSQL doesn't number that.
        [Fact]
        public async Task A_table_goes_on_numbering_where_its_type_can()
        {
            await _server.ExecAsync(_name, """
                CREATE TABLE t (id int unsigned AUTO_INCREMENT PRIMARY KEY, v int) AUTO_INCREMENT = 100;
                INSERT INTO t (v) VALUES (1), (2), (3);
                DELETE FROM t WHERE v = 3;
                CREATE TABLE wide (id bigint unsigned AUTO_INCREMENT PRIMARY KEY);
                INSERT INTO wide VALUES (7);
                """);

            var column = Column(await ReviewAsync("t"), "id");
            var wide = Column(await ReviewAsync("wide"), "id");
            await CompletedAsync("t");
            await CompletedAsync("wide");
            await PostgresAsync("insert into t (v) values (4)");

            Assert.Equal([["100", "1"], ["101", "2"], ["102", "4"]], await RowsAsync(isTarget: true, "t"));
            Assert.Equal(["Fact: PostgreSQL numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."], Remarks(column));
            Assert.Equal([["7"]], await RowsAsync(isTarget: true, "wide"));
            Assert.Equal("numeric(20,0)", Text(wide, "targetType"));
            Assert.Equal(["Loss: The new column is a plain number, and PostgreSQL won't number new rows by itself: it doesn't number columns of type numeric(20,0)."], Remarks(wide));
        }

        // What applications of the two servers mean by tinyint(1) finds its place in a table that has it as a boolean.
        [Fact]
        public async Task A_tinyint_goes_into_an_existing_boolean()
        {
            await _server.ExecAsync(_name, "CREATE TABLE t (id int PRIMARY KEY, done tinyint(1)); INSERT INTO t VALUES (1, 1), (2, 0), (3, NULL)");
            await PostgresAsync("create table t (id bigint primary key, done boolean, more int default 3)");

            var review = await ReviewAsync("t", "Append");
            await CompletedAsync("t", "Append");

            Assert.NotNull(Text(Column(review, "done"), "canStop"));
            Assert.Equal([["1", "true", "3"], ["2", "false", "3"], ["3", null, "3"]], await RowsAsync(isTarget: true, "t"));
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlToPostgresCopyTestsOnMySql : MySqlToPostgresCopyTests
    {
        public MySqlToPostgresCopyTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlToPostgresCopyTestsOnMariaDb : MySqlToPostgresCopyTests
    {
        public MySqlToPostgresCopyTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}

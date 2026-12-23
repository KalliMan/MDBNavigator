using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using static MDBNavigator.API.Tests.Infrastructure.MySqlCopyServer;

namespace MDBNavigator.API.Tests
{
    // A table copied from MySQL and from MariaDB to SQL Server, and its review, through the endpoints and the hub. What the reading half
    // does by itself is in MySqlTransferReaderTests, and what every direction has in common in PostgresToSqlServerCopyTests.
    // The name leaves MySQL out on purpose: CLAUDE.md's two parts of the tests are told apart by it, and this class needs SQL
    // Server's container, which only the other part has.
    [Collection(SqlServerCollection.Name)]
    public sealed class ToSqlServerCopyTests : IClassFixture<MySqlPairFixture>, IAsyncLifetime
    {
        private const string MySql = "MySQL";
        private const string MariaDb = "MariaDB";
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

        private readonly SqlServerAppFixture _fixture;
        private readonly MySqlPairFixture _servers;
        private readonly string _database = $"cross_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _sqlServer = "";

        public ToSqlServerCopyTests(SqlServerAppFixture fixture, MySqlPairFixture servers)
        {
            _fixture = fixture;
            _servers = servers;
        }

        public async Task InitializeAsync()
        {
            // SqlServerClient sets SqlClient up for this process, which has to happen before its first SqlConnection.
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            await SqlServerAsync($"CREATE DATABASE {_database}", "master");
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _sqlServer = await _fixture.ConnectAsync(_session);
            _hub = await _session.ListenAsync();
        }

        public async Task DisposeAsync()
        {
            await _hub.DisposeAsync();
            _session.Dispose();
            await _servers.MySql.ExecAsync("", $"DROP DATABASE IF EXISTS {_database}");
            await _servers.MariaDb.ExecAsync("", $"DROP DATABASE IF EXISTS {_database}");
            await SqlServerAsync($"ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_database};", "master");
        }

        // ---- Helpers ----

        private MySqlCopyServer Server(string product) => product == MariaDb ? _servers.MariaDb : _servers.MySql;

        // Runs the script in a new database of the server and connects the app to it. Returns the connection's id.
        private async Task<string> MakeAsync(string product, string sql)
        {
            await Server(product).ExecAsync("", $"CREATE DATABASE {_database} CHARACTER SET utf8mb4; USE {_database}; {sql}");
            var connected = await (await _session.Client.PostAsJsonAsync("/api/databaseConnection/connect", new
            {
                serverType = "MySQL", serverName = Server(product).Host, port = Server(product).Port, userName = MySqlServerFixture.RootUser, password = MySqlServerFixture.RootPassword, databaseName = _database
            }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            return Text(connected, "connectionId")!;
        }

        private async Task SqlServerAsync(string sql, string? database = null)
        {
            await using var connection = await OpenSqlServerAsync(database);
            await using var command = new SqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private async Task<SqlConnection> OpenSqlServerAsync(string? database = null)
        {
            var connection = new SqlConnection(new SqlConnectionStringBuilder
            {
                DataSource = $"tcp:{_fixture.Host},{_fixture.Port}", UserID = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword,
                InitialCatalog = database ?? _database, TrustServerCertificate = true, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        private async Task<List<string?[]>> StoredAsync(string table)
        {
            await using var connection = await OpenSqlServerAsync();
            return await SqlServerRows.ReadAsync(connection, table);
        }

        // The database's tables, "" for none.
        private async Task<string> TablesAsync()
        {
            await using var connection = await OpenSqlServerAsync();
            await using var command = new SqlCommand("SELECT STRING_AGG(name, ',') WITHIN GROUP (ORDER BY name) FROM sys.tables", connection);
            return await command.ExecuteScalarAsync() as string ?? "";
        }

        // The source's rows in shared texts, by its reading half, ordered by the first column.
        private async Task<List<string?[]>> SourceAsync(string product, string table)
        {
            await using var client = await Server(product).ConnectAsync(new Place(Server(product), _database, table));
            await using var source = await client.TransferReader.Open(_database, table);
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                rows.Add(row);
            }
            return [.. rows.OrderBy(row => int.Parse(row[0]!))];
        }

        private Dictionary<string, object?> Body(string source, string table, string mode) => new()
        {
            ["sourceConnectionId"] = source, ["sourceDatabase"] = _database, ["sourceSchema"] = _database, ["sourceTable"] = table,
            ["targetConnectionId"] = _sqlServer, ["targetDatabase"] = _database, ["targetSchema"] = "dbo", ["targetTable"] = table, ["mode"] = mode
        };

        private async Task<JsonElement> ReviewAsync(string source, string table, string mode = "Create")
            => await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", Body(source, table, mode)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

        private async Task<string> StartAsync(string source, string table, string mode = "Create")
        {
            var copyId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/tableCopy", new Dictionary<string, object?>(Body(source, table, mode)) { ["copyId"] = copyId }).ShouldBeAsync(HttpStatusCode.Accepted);
            return copyId;
        }

        private async Task<JsonElement> CompletedAsync(string source, string table, string mode = "Create")
        {
            var finished = await _hub.WaitForCopyFinishedAsync(await StartAsync(source, table, mode), CopyTimeout);
            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
            return finished;
        }

        private static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

        private static JsonElement Column(JsonElement review, string name) => review.GetProperty("columns").EnumerateArray().Single(column => Text(column, "name") == name);

        private static string[] Remarks(JsonElement element) => [.. element.GetProperty("remarks").EnumerateArray().Select(remark => $"{Text(remark, "weight")}: {Text(remark, "text")}")];

        // ---- A new table ----

        [Theory]
        [InlineData(MySql)]
        [InlineData(MariaDb)]
        public async Task A_table_with_every_type_arrives_as_it_was_and_as_the_review_said(string product)
        {
            var source = await MakeAsync(product, MySqlAllTypes.CreateSql(product == MariaDb));
            var expected = await SourceAsync(product, "all_types");

            var review = await ReviewAsync(source, "all_types");
            var finished = await CompletedAsync(source, "all_types");

            Assert.Equal(4, expected.Count);
            Assert.Equal(expected, await StoredAsync("dbo.all_types"));
            Assert.Equal(["bigint", .. MySqlAllTypes.Of(product == MariaDb).Select(type => type.SqlServer), "int"], review.GetProperty("columns").Strings("targetType"));
            Assert.Null(Text(review, "blocker"));
            Assert.Empty(Remarks(review));
            Assert.Equal(["Loss: The new column is a plain number: SQL Server won't number new rows by itself."], Remarks(Column(review, "id")));
            Assert.Equal("The copy stops if a date is 0000-00-00 00:00:00.", Text(Column(review, "ts"), "canStop"));
            Assert.Equal("The copy stops if a time is negative, or 24 hours or more.", Text(Column(review, "ti"), "canStop"));
            Assert.Null(Text(Column(review, "te"), "canStop"));
            Assert.StartsWith("The copy stops if a geometry has a coordinate that is no number (NaN or infinity)", Text(Column(review, "po"), "canStop"));
            Assert.Contains("Fact: Copied as text.", Remarks(Column(review, "en")));
            Assert.Equal(4, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Empty(finished.GetProperty("skippedColumns").EnumerateArray());

            // The script makes the same table.
            var script = Text(review, "script")!;
            Assert.StartsWith($"-- The table {_database}.all_types of {product} ", script);
            await SqlServerAsync("DROP TABLE dbo.all_types");
            var run = await SqlServerAppFixture.RunAsync(_session, _sqlServer, script, _hub, _database);
            Assert.True(Text(run.Finished, "status") == "Completed", $"The script failed: {Text(run.Finished, "error")}\n{script}");
            Assert.Equal("all_types", await TablesAsync());
        }

        [Theory]
        [InlineData(MySql)]
        [InlineData(MariaDb)]
        public async Task Rows_are_added_to_an_existing_table(string product)
        {
            var source = await MakeAsync(product, "CREATE TABLE t (id int PRIMARY KEY, Name varchar(20), done tinyint(1)); INSERT INTO t VALUES (1, 'a', 1), (2, NULL, 0)");
            await SqlServerAsync("CREATE TABLE dbo.t (id bigint PRIMARY KEY, name nvarchar(10), done int, more int DEFAULT 3); INSERT dbo.t VALUES (0, N'z', 0, 0);");

            await CompletedAsync(source, "t", "Append");

            Assert.Equal([["0", "z", "0", "0"], ["1", "a", "1", "3"], ["2", null, "0", "3"]], await StoredAsync("dbo.t"));
        }

        // ---- What stops a copy ----

        // The user gets the row's key and the value, the log neither.
        [Theory]
        [InlineData(MySql)]
        [InlineData(MariaDb)]
        public async Task A_value_without_a_shared_form_stops_the_copy_and_is_not_logged(string product)
        {
            var key = $"secret-{Guid.NewGuid():N}";
            var source = await MakeAsync(product, $"SET sql_mode = ''; CREATE TABLE t (v time, id varchar(60) PRIMARY KEY); INSERT INTO t VALUES (NULL, 'first'), ('-101:02:03', '{key}')");

            var copyId = await StartAsync(source, "t");
            var finished = await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);

            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal($"The row with id = {key}, column v: it isn't a time from 00:00:00 to 23:59:59.9999999. The value is \"-101:02:03\".", Text(finished, "error"));
            Assert.Equal("", await TablesAsync());
            var log = _fixture.App.Factory.Log;
            Assert.Contains("TransferValueException: Row 2, column v:", Assert.Single(log.With($"Table copy {copyId}")));
            Assert.DoesNotContain("101:02:03", Assert.Single(log.With(copyId)));
            Assert.Empty(log.With(key));
        }

        [Theory]
        [InlineData(MySql)]
        [InlineData(MariaDb)]
        public async Task Stop_ends_a_running_copy_and_leaves_no_table(string product)
        {
            var source = await MakeAsync(product, """
                CREATE TABLE digits (d int); INSERT INTO digits VALUES (0),(1),(2),(3),(4),(5),(6),(7),(8),(9);
                CREATE TABLE big (id int PRIMARY KEY, v varchar(100));
                INSERT INTO big SELECT a.d + 10 * b.d + 100 * c.d + 1000 * d.d + 10000 * e.d + 100000 * f.d AS n, REPEAT('x', 100) FROM digits a, digits b, digits c, digits d, digits e, digits f ORDER BY n;
                """);
            var copyId = await StartAsync(source, "big");
            Assert.NotNull(await _hub.WaitForCopyProgressAsync(copyId, progress => progress.GetProperty("rowsCopied").GetInt64() > 0, CopyTimeout));

            await _session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", null).ShouldBeAsync(HttpStatusCode.NoContent);

            Assert.Equal("Cancelled", Text(await _hub.WaitForCopyFinishedAsync(copyId, StopTimeout), "status"));
            Assert.Equal("", await TablesAsync());
            // The source isn't held any more either.
            await using var connection = Server(product).Root(_database);
            await connection.OpenAsync();
            await new MySqlCommand("SET SESSION lock_wait_timeout = 5; DROP TABLE big", connection).ExecuteNonQueryAsync();
        }
    }
}

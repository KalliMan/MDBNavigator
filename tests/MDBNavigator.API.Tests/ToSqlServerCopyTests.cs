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
    // A table copied from MySQL and from MariaDB to SQL Server, and its review, through the endpoints and the hub, and one copied the
    // other way round. What the halves of MySQL do by themselves is in MySqlTransferReaderTests and MySqlTransferWriterTests, and what
    // every direction has in common in PostgresToSqlServerCopyTests.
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

        // From SQL Server to a new table of the same name.
        private Dictionary<string, object?> Reversed(string target, string table) => new()
        {
            ["sourceConnectionId"] = _sqlServer, ["sourceDatabase"] = _database, ["sourceSchema"] = "dbo", ["sourceTable"] = table,
            ["targetConnectionId"] = target, ["targetDatabase"] = _database, ["targetSchema"] = _database, ["targetTable"] = table, ["mode"] = "Create"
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
            Assert.Equal(["Fact: SQL Server numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."], Remarks(Column(review, "id")));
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

        // The source is a deleted row ahead. The new table goes on after the highest row it has. SQL Server numbers a decimal too, which
        // is where a bigint unsigned finds room.
        [Theory]
        [InlineData(MySql)]
        [InlineData(MariaDb)]
        public async Task A_table_goes_on_numbering(string product)
        {
            var source = await MakeAsync(product, "CREATE TABLE t (id bigint unsigned AUTO_INCREMENT PRIMARY KEY, v int) AUTO_INCREMENT = 100; INSERT INTO t (v) VALUES (1), (2), (3); DELETE FROM t WHERE v = 3");

            var column = Column(await ReviewAsync(source, "t"), "id");
            await CompletedAsync(source, "t");
            await SqlServerAsync("INSERT dbo.t (v) VALUES (4)");

            Assert.Equal([["100", "1"], ["101", "2"], ["102", "4"]], await StoredAsync("dbo.t"));
            Assert.Equal("decimal(20,0)", Text(column, "targetType"));
            Assert.Equal(["Fact: SQL Server numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."], Remarks(column));
        }

        // ---- The other way round ----

        // Name, SQL Server's type, the new column's in MySQL and in MariaDB when that differs, then the ordinary, the smallest and the
        // largest value, and what is stored of them where that isn't the same.
        private static readonly (string Name, string Type, string Becomes, string? InMariaDb, string[] Values, string?[]? Stored)[] SqlServerTypes =
        [
            ("bi", "bit", "tinyint(1)", null, ["1", "0", "1"], ["1", "0", "1"]),
            ("t1", "tinyint", "smallint", null, ["7", "0", "255"], null),
            ("i8", "bigint", "bigint", null, ["0", "-9223372036854775808", "9223372036854775807"], null),
            ("de", "decimal(38,10)", "decimal(38,10)", null, ["1.5", "-9999999999999999999999999999.9999999999", "9999999999999999999999999999.9999999999"], null),
            ("mo", "money", "decimal(19,4)", null, ["1.5", "-922337203685477.5808", "922337203685477.5807"], null),
            ("re", "real", "float", null, ["0.1", "-3.4028235E38", "3.4028235E38"], null),
            ("fl", "float", "double", null, ["0.1E0 + 0.2E0", "-1.7976931348623157E308", "1.7976931348623157E308"], null),
            ("da", "date", "date", null, ["'2024-02-29'", "'0001-01-01'", "'9999-12-31'"], null),
            ("t7", "time(7)", "time(6)", null, ["'13:45:07.5'", "'00:00'", "'23:59:59.9999999'"], ["13:45:07.5", "00:00:00", "23:59:59.999999"]),
            ("d7", "datetime2(7)", "datetime(6)", null, ["'2026-12-23T13:45:07.12'", "'0001-01-01'", "'9999-12-31T23:59:59.9999999'"], ["2026-12-23 13:45:07.12", "0001-01-01 00:00:00", "9999-12-31 23:59:59.999999"]),
            ("o3", "datetimeoffset(3)", "datetime(3)", null, ["'2026-12-23T13:45:07.125+05:30'", "'0001-01-01T00:00:00+00:00'", "'9999-12-31T23:59:59.999+00:00'"], ["2026-12-23 08:15:07.125", "0001-01-01 00:00:00", "9999-12-31 23:59:59.999"]),
            ("n5", "nvarchar(5)", "varchar(5)", null, ["N'a  '", "N''", "N'漢漢漢漢漢'"], null),
            ("nm", "nvarchar(max)", "longtext", null, ["N'tab' + NCHAR(9) + N' \\ '' \" 😀'", "N''", "REPLICATE(CAST(N'ü' AS nvarchar(max)), 5000)"], null),
            ("vb", "varbinary(max)", "longblob", null, ["0x00FF0A275C", "0x", "CAST(REPLICATE(CAST('x' AS varchar(max)), 9000) AS varbinary(max))"], null),
            ("ui", "uniqueidentifier", "char(36)", "uuid", ["'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "'00000000-0000-0000-0000-000000000000'", "'ffffffff-ffff-ffff-ffff-ffffffffffff'"], null)
        ];

        [Theory]
        [InlineData(MySql)]
        [InlineData(MariaDb)]
        public async Task A_table_of_SQL_Server_arrives_as_it_was_and_as_the_review_said(string product)
        {
            await SqlServerAsync($"""
                CREATE TABLE dbo.typed (id int PRIMARY KEY, {string.Join(", ", SqlServerTypes.Select(type => $"{type.Name} {type.Type}"))});
                {string.Concat(Enumerable.Range(0, 3).Select(row => $"INSERT dbo.typed VALUES ({row + 1}, {string.Join(", ", SqlServerTypes.Select(type => type.Values[row]))});\n"))}
                INSERT dbo.typed (id) VALUES (4);
                """);
            var expected = await StoredAsync("dbo.typed");
            foreach (var (stored, column) in SqlServerTypes.Select((type, i) => (type.Stored, i + 1)).Where(type => type.Stored is not null))
            {
                Enumerable.Range(0, 3).ToList().ForEach(row => expected[row][column] = stored![row]);
            }
            var target = await MakeAsync(product, "DO 0");
            var body = Reversed(target, "typed");

            var review = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var copyId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/tableCopy", new Dictionary<string, object?>(body) { ["copyId"] = copyId }).ShouldBeAsync(HttpStatusCode.Accepted);
            var finished = await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);

            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
            Assert.Equal(4, expected.Count);
            Assert.Equal(expected, await SourceAsync(product, "typed"));
            Assert.Null(Text(review, "blocker"));
            Assert.Equal(["int", .. SqlServerTypes.Select(type => product == MariaDb ? type.InMariaDb ?? type.Becomes : type.Becomes)], review.GetProperty("columns").Strings("targetType"));
            Assert.Equal([$"Loss: {product} keeps 6 digits of a second; a seventh is cut."], Remarks(Column(review, "d7")));
            Assert.Equal(["Loss: The target's column keeps no offset: the times are stored in UTC."], Remarks(Column(review, "o3")));
        }

        [Theory]
        [InlineData(MySql)]
        [InlineData(MariaDb)]
        public async Task A_table_of_SQL_Server_goes_on_numbering(string product)
        {
            await SqlServerAsync("CREATE TABLE dbo.t (id int IDENTITY(100, 10) PRIMARY KEY, v int); INSERT dbo.t (v) VALUES (1), (2), (3); DELETE dbo.t WHERE v = 3;");
            var target = await MakeAsync(product, "DO 0");

            var review = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", Reversed(target, "t")).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var copyId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/tableCopy", new Dictionary<string, object?>(Reversed(target, "t")) { ["copyId"] = copyId }).ShouldBeAsync(HttpStatusCode.Accepted);
            Assert.Equal("Completed", Text(await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout), "status"));
            await Server(product).ExecAsync(_database, "INSERT INTO t (v) VALUES (4)");

            Assert.Equal([["100", "1"], ["110", "2"], ["111", "4"]], await SourceAsync(product, "t"));
            Assert.Equal(["Loss: The source numbers this column in steps of 10, which isn't copied.", $"Fact: {product} numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."], Remarks(Column(review, "id")));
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

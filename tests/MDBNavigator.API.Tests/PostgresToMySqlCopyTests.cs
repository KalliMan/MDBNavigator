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
    // A table copied from PostgreSQL to MySQL and to MariaDB, and its review, through the endpoints and the hub. The other source is in
    // ToSqlServerCopyTests; what each half does by itself in PostgresTransferReaderTests and MySqlTransferWriterTests, and what every
    // direction has in common in PostgresToSqlServerCopyTests.
    public abstract class PostgresToMySqlCopyTests : IAsyncLifetime
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
        // The writing half waits up to 10 seconds for a server that doesn't answer to a stop.
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

        private readonly MySqlServerFixture _fixture;
        private readonly MySqlCopyServer _server;
        // The source's schema and the target's database.
        private readonly string _name = $"cross_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _postgres = "";
        private string _target = "";

        protected PostgresToMySqlCopyTests(MySqlServerFixture fixture)
        {
            _fixture = fixture;
            _server = new MySqlCopyServer(fixture.Host, fixture.Port, fixture.IsMariaDb);
        }

        public async Task InitializeAsync()
        {
            await _server.ExecAsync("", $"CREATE DATABASE {_name} CHARACTER SET utf8mb4");
            await PostgresAsync($"create schema {_name}");
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _postgres = await _session.ConnectAsync();
            _target = await _fixture.ConnectAsync(_session);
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

        private bool IsMariaDb => _server.IsMariaDb;

        // In the test's schema.
        private async Task PostgresAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = _fixture.App.PgHost, Port = _fixture.App.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword,
                Database = AppFixture.Database, SearchPath = _name, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
            await command.ExecuteNonQueryAsync();
        }

        // A table's rows in shared texts, by the reading half of its server, ordered by the first column.
        private async Task<List<string?[]>> RowsAsync(bool isTarget, string table)
        {
            await using var client = isTarget
                ? await _server.ConnectAsync(new Place(_server, _name, table))
                : await new PostgresProvider().ConnectAsync(new ConnectionSettings
                {
                    ServerType = ServerType.PostgreSQL, ServerName = _fixture.App.PgHost, Port = _fixture.App.PgPort,
                    UserName = AppFixture.PgUser, Password = AppFixture.PgPassword, DatabaseName = AppFixture.Database
                }, [IPAddress.Loopback], AppFixture.Database);
            await using var source = await client.TransferReader.Open(_name, table);
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                rows.Add(row);
            }
            return [.. rows.OrderBy(row => int.Parse(row[0]!))];
        }

        // The target database's tables, "" for none.
        private Task<string> TablesAsync() => _server.TextAsync("", $"SELECT COALESCE(GROUP_CONCAT(TABLE_NAME ORDER BY TABLE_NAME), '') FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{_name}'");

        private Dictionary<string, object?> Body(string table, string mode) => new()
        {
            ["sourceConnectionId"] = _postgres, ["sourceDatabase"] = AppFixture.Database, ["sourceSchema"] = _name, ["sourceTable"] = table,
            ["targetConnectionId"] = _target, ["targetDatabase"] = _name, ["targetSchema"] = _name, ["targetTable"] = table, ["mode"] = mode
        };

        private async Task<JsonElement> ReviewAsync(string table, string mode = "Create")
            => await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", Body(table, mode)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

        private async Task<string> StartAsync(string table, string mode = "Create")
        {
            var copyId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/tableCopy", new Dictionary<string, object?>(Body(table, mode)) { ["copyId"] = copyId }).ShouldBeAsync(HttpStatusCode.Accepted);
            return copyId;
        }

        private async Task<JsonElement> CompletedAsync(string table, string mode = "Create")
        {
            var finished = await _hub.WaitForCopyFinishedAsync(await StartAsync(table, mode), CopyTimeout);
            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
            return finished;
        }

        private static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

        private static JsonElement Column(JsonElement review, string name) => review.GetProperty("columns").EnumerateArray().Single(column => Text(column, "name") == name);

        // "Loss: The sentence."
        private static string[] Remarks(JsonElement element) => [.. element.GetProperty("remarks").EnumerateArray().Select(remark => $"{Text(remark, "weight")}: {Text(remark, "text")}")];

        // What the result of a copy says, worked out from its review.
        private static string[] NotesOf(JsonElement review) =>
        [
            .. review.GetProperty("remarks").Strings("text"),
            .. review.GetProperty("columns").EnumerateArray().SelectMany(column => column.GetProperty("remarks").Strings("text").Select(text => $"Column {Text(column, "name")}: {text}"))
        ];

        // ---- A new table ----

        // Name, PostgreSQL's type, the new column's, then the ordinary, the smallest and the largest value. A fourth row has NULLs.
        private static (string Name, string Type, string Becomes, string[] Values)[] Types(bool isMariaDb) =>
        [
            ("bo", "boolean", "tinyint(1)", ["true", "false", "true"]),
            ("i2", "smallint", "smallint", ["7", "-32768", "32767"]),
            ("i4", "integer", "int", ["0", "-2147483648", "2147483647"]),
            ("i8", "bigint", "bigint", ["0", "-9223372036854775808", "9223372036854775807"]),
            ("de", "numeric", "decimal(65,30)", ["1.500", "-99999999999999999999999999999999999.999999999999999999999999999999", "0.000000000000000000000000000001"]),
            ("d10", "numeric(10,2)", "decimal(10,2)", ["0.1", "-99999999.99", "99999999.99"]),
            ("f4", "real", "float", ["0.1", "-3.4028235e38", "3.4028235e38"]),
            ("f8", "double precision", "double", ["0.1::float8 + 0.2", "-1.7976931348623157e308", "1.7976931348623157e308"]),
            ("te", "text", "longtext", [@"E'tab\there\nline\r\\ \\N '' "" \U0001F600 漢字 ż '", "''", "repeat('ü', 5000)"]),
            ("v5", "varchar(5)", "varchar(5)", ["'a  '", "''", "'漢漢漢漢漢'"]),
            ("c4", "char(4)", "varchar(4)", ["'ab'", "''", "'abcd'"]),
            ("by", "bytea", "longblob", [@"'\x00ff0a275c'", @"'\x'", "decode(repeat('ab', 9000), 'hex')"]),
            ("da", "date", "date", ["'2024-02-29'", "'0001-01-01'", "'9999-12-31'"]),
            ("ti", "time", "time(6)", ["'13:45:07.5'", "'00:00'", "'23:59:59.999999'"]),
            ("ts", "timestamp", "datetime(6)", ["'2026-12-23 13:45:07.120'", "'0001-01-01'", "'9999-12-31 23:59:59.999999'"]),
            ("tz", "timestamptz(3)", "datetime(3)", ["'2026-12-23 13:45:07.125+05:30'", "'0001-01-01 00:00+00'", "'9999-12-31 23:59:59.999+00'"]),
            ("uu", "uuid", isMariaDb ? "uuid" : "char(36)", ["'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "'00000000-0000-0000-0000-000000000000'", "'ffffffff-ffff-ffff-ffff-ffffffffffff'"]),
            ("js", "json", "json", ["""'{"b":1.50, "a":2, "b":3}'""", "'null'", "'[]'"]),
            ("en", "mood", "varchar(63)", ["'ok'", "'sad'", "'ok'"]),
            ("iv", "interval", "longtext", ["'1 year -3 days 04:05:06.7'", "'0'", "'178000000 years'"]),
            // Its name would end a comment and a statement of the script, if that let it.
            ("a`b'/*\n;--*/\"", "text[]", "longtext", ["array['a', null, 'q\"r', 'x,y']", "'{}'", "array[repeat('x', 5000)]"])
        ];

        [Fact]
        public async Task A_table_with_every_type_arrives_as_it_was_and_as_the_review_said()
        {
            var types = Types(IsMariaDb);
            await PostgresAsync($"""
                create type mood as enum ('sad', 'ok');
                create table all_types (id int primary key, {string.Join(", ", types.Select(type => $"\"{type.Name.Replace("\"", "\"\"")}\" {type.Type}"))}, twice int generated always as (id * 2) stored);
                {string.Concat(Enumerable.Range(0, 3).Select(row => $"insert into all_types values ({row + 1}, {string.Join(", ", types.Select(type => type.Values[row]))});\n"))}
                insert into all_types (id) values (4);
                """);
            var expected = await RowsAsync(isTarget: false, "all_types");
            Assert.Equal(4, expected.Count);
            // What the review announces: true and false are 1 and 0, the time is that of UTC, and MySQL's json has an order of its own.
            int Place(string name) => 1 + Array.FindIndex(types, type => type.Name == name);
            foreach (var row in expected.Take(3))
            {
                row[Place("bo")] = row[Place("bo")] == "true" ? "1" : "0";
                row[Place("tz")] = row[Place("tz")]!.Replace("+00:00", "");
            }
            if (!IsMariaDb)
            {
                expected[0][Place("js")] = """{"a": 2, "b": 3}""";
            }

            var review = await ReviewAsync("all_types");
            Assert.Equal("", await TablesAsync());
            var finished = await CompletedAsync("all_types");

            Assert.Equal(expected, await RowsAsync(isTarget: true, "all_types"));
            Assert.Null(Text(review, "blocker"));
            Assert.Equal(["id", .. types.Select(type => type.Name), "twice"], review.GetProperty("columns").Strings("targetName"));
            Assert.Equal(["int", .. types.Select(type => type.Becomes), "int"], review.GetProperty("columns").Strings("targetType"));
            Assert.Equal(["Loss: The target's column keeps no offset: the times are stored in UTC."], Remarks(Column(review, "tz")));
            Assert.Null(Text(Column(review, "i4"), "canStop"));
            Assert.Equal("The copy stops if a number is NaN or infinite.", Text(Column(review, "f8"), "canStop"));
            Assert.Equal(4, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Empty(finished.GetProperty("skippedColumns").EnumerateArray());
            Assert.Equal(NotesOf(review), finished.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));

            // The script makes the same table.
            var script = Text(review, "script")!;
            Assert.StartsWith($"-- The table {_name}.all_types of PostgreSQL, made for {(IsMariaDb ? "MariaDB" : "MySQL")}", script);
            Assert.Contains(". This makes the table without its rows.\n", script);
            var definition = await _server.DefinitionAsync(_name, "all_types");
            await _server.ExecAsync(_name, "DROP TABLE all_types");
            var run = await MySqlServerFixture.RunAsync(_session, _target, script, _hub, _name);
            Assert.True(Text(run.Finished, "status") == "Completed", $"The script failed: {Text(run.Finished, "error")}\n{script}");
            Assert.Equal(definition, await _server.DefinitionAsync(_name, "all_types"));
        }

        // The source's sequence is far ahead. The new table goes on after the highest row it has. A second column that numbers itself
        // would need an index, which a new table doesn't get.
        [Fact]
        public async Task A_table_goes_on_numbering()
        {
            await PostgresAsync("create table t (id serial primary key, ticket bigint generated always as identity, v int); insert into t (v) values (1), (2); select setval('t_id_seq', 1000);");
            var product = IsMariaDb ? "MariaDB" : "MySQL";

            var review = await ReviewAsync("t");
            await CompletedAsync("t");
            await _server.ExecAsync(_name, "INSERT INTO t (ticket, v) VALUES (9, 3)");

            Assert.Equal([["1", "1", "1"], ["2", "2", "2"], ["3", "9", "3"]], await RowsAsync(isTarget: true, "t"));
            Assert.Equal([$"Fact: {product} numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."], Remarks(Column(review, "id")));
            Assert.Equal([$"Loss: The new column is a plain number, and {product} won't number new rows by itself: it numbers only a column that comes first in a key."], Remarks(Column(review, "ticket")));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Rows_are_added_to_an_existing_table()
        {
            await PostgresAsync("create table t (id int primary key, \"Name\" varchar(20), at timestamptz, extra text); insert into t values (1, 'a', '2026-07-01 12:00+02', 'x'), (2, null, null, null)");
            await _server.ExecAsync(_name, "CREATE TABLE t (id bigint PRIMARY KEY, name varchar(10), at timestamp NULL, more int DEFAULT 3); INSERT INTO t VALUES (0, 'z', NULL, 0)");

            var review = await ReviewAsync("t", "Append");
            var finished = await CompletedAsync("t", "Append");

            Assert.Equal([["0", "z", null, "0"], ["1", "a", "2026-07-01 10:00:00+00:00", "3"], ["2", null, null, "3"]], await RowsAsync(isTarget: true, "t"));
            Assert.Null(Text(review, "blocker"));
            Assert.Null(Text(review, "script"));
            Assert.Equal(("name", "varchar(10)"), (Text(Column(review, "Name"), "targetName"), Text(Column(review, "Name"), "targetType")));
            Assert.Equal("The copy stops if a text has more than 10 characters.", Text(Column(review, "Name"), "canStop"));
            Assert.Equal(["Loss: Not copied: the target has no column of that name."], Remarks(Column(review, "extra")));
            Assert.Equal(["extra"], finished.GetProperty("skippedColumns").EnumerateArray().Select(column => column.GetString()));
        }

        // ---- What stops a copy ----

        // The user gets the row's key and the value, the log neither. The app finds the first, the server the second.
        [Theory]
        [InlineData("numeric", "1e35", "column v: decimal(65,30) has room for 35 digits before the point, and the value has more. The value is \"100000000000000000000000000000000000\".")]
        [InlineData("text", "'98765 no address'", "column v: Error 1292 (22007): Incorrect inet6 value: '98765 no address' for column `")]
        public async Task A_value_that_does_not_fit_stops_the_copy_and_is_not_logged(string type, string value, string problem)
        {
            var isServers = type == "text";
            if (isServers && !IsMariaDb)
            {
                // MySQL has no type whose values only the server can read.
                return;
            }
            var key = $"secret-{Guid.NewGuid():N}";
            await PostgresAsync($"create table t (v {type}, id varchar(60) primary key); insert into t values (null, 'first'), ({value}, '{key}')");
            if (isServers)
            {
                await _server.ExecAsync(_name, "CREATE TABLE t (v inet6, id varchar(60))");
            }

            var copyId = await StartAsync("t", isServers ? "Append" : "Create");
            var finished = await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);

            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal(JsonValueKind.Null, finished.GetProperty("errorCode").ValueKind);
            Assert.StartsWith($"The row with id = {key}, {problem}", Text(finished, "error"));
            Assert.Equal(isServers ? "t" : "", await TablesAsync());
            NotLogged(copyId, key, "98765", "100000000000000000000000000000000000");
        }

        [Fact]
        public async Task A_duplicate_key_of_the_target_undoes_all_and_is_not_logged()
        {
            var twice = $"secret-{Guid.NewGuid():N}";
            await PostgresAsync($"create table t (id varchar(60) primary key); insert into t values ('{twice}'), ('{twice.ToUpperInvariant()}')");

            var review = await ReviewAsync("t");
            var copyId = await StartAsync("t");
            var finished = await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);

            Assert.Contains($"Fact: In a key {(IsMariaDb ? "MariaDB" : "MySQL")} compares texts by the table's collation,", Remarks(review)[0]);
            Assert.StartsWith($"Error 1062 (23000): Duplicate entry '{twice.ToUpperInvariant()}' for key ", Text(finished, "error"));
            Assert.Equal("", await TablesAsync());
            NotLogged(copyId, twice, twice.ToUpperInvariant());
        }

        private void NotLogged(string copyId, params string[] values)
        {
            var log = _fixture.App.Factory.Log;
            Assert.NotEmpty(log.With($"Table copy {copyId}"));
            Assert.All(values, value => Assert.Empty(log.With(value)));
        }

        // As the public demo's user of MariaDB.
        [Fact]
        public async Task A_review_needs_no_right_to_write()
        {
            var reader = $"reader_{Guid.NewGuid():N}"[..32];
            await PostgresAsync("create table t (id int primary key, v text)");
            await _server.ExecAsync("", $"CREATE USER '{reader}'@'%' IDENTIFIED BY 'Read-only-1'; GRANT SELECT ON {_name}.* TO '{reader}'@'%'");
            try
            {
                var body = Body("t", "Create");
                body["targetConnectionId"] = await _fixture.ConnectAsync(_session, _fixture.ConnectBody(reader, "Read-only-1", _name));

                var review = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

                Assert.Null(Text(review, "blocker"));
                Assert.Contains("CREATE TABLE", Text(review, "script"));
            }
            finally
            {
                await _server.ExecAsync("", $"DROP USER '{reader}'@'%'");
            }
        }

        [Fact]
        public async Task Stop_ends_a_running_copy_and_leaves_no_table()
        {
            await PostgresAsync("create table big as select g as id, repeat('x', 100) as v from generate_series(1, 2000000) g; alter table big add primary key (id)");
            var copyId = await StartAsync("big");
            Assert.NotNull(await _hub.WaitForCopyProgressAsync(copyId, progress => progress.GetProperty("rowsCopied").GetInt64() > 0, CopyTimeout));

            await _session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", null).ShouldBeAsync(HttpStatusCode.NoContent);

            Assert.Equal("Cancelled", Text(await _hub.WaitForCopyFinishedAsync(copyId, StopTimeout), "status"));
            Assert.Equal("", await TablesAsync());
            // The source is let go: its transaction would hold the table's lock.
            await PostgresAsync("set lock_timeout = '3s'; drop table big");
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class PostgresToMySqlCopyTestsOnMySql : PostgresToMySqlCopyTests
    {
        public PostgresToMySqlCopyTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class PostgresToMySqlCopyTestsOnMariaDb : PostgresToMySqlCopyTests
    {
        public PostgresToMySqlCopyTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}

using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.PostgreSQL;
using MDBNavigator.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using Npgsql;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // A table copied from PostgreSQL to SQL Server, and its review, through the endpoints and the hub: the first direction across
    // database types. What each half does by itself is in PostgresTransferReaderTests and SqlServerTransferWriterTests.
    // Each test has a schema of its own in PostgreSQL and a database of its own in SQL Server.
    [Collection(SqlServerCollection.Name)]
    public sealed class PostgresToSqlServerCopyTests : IAsyncLifetime
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
        // The writing half waits 3 seconds for a server that doesn't answer to a stop.
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

        private readonly SqlServerAppFixture _fixture;
        private readonly string _schema = $"cross_{Guid.NewGuid():N}";
        private readonly string _database = $"cross_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _postgres = "";
        private string _sqlServer = "";

        public PostgresToSqlServerCopyTests(SqlServerAppFixture fixture) => _fixture = fixture;

        public async Task InitializeAsync()
        {
            // SqlServerClient sets SqlClient up for this process, which has to happen before its first SqlConnection.
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            await PostgresAsync($"create schema {_schema}");
            await SqlServerAsync($"CREATE DATABASE {_database}", "master");
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _postgres = await _session.ConnectAsync();
            _sqlServer = await _fixture.ConnectAsync(_session);
            _hub = await _session.ListenAsync();
        }

        public async Task DisposeAsync()
        {
            await _hub.DisposeAsync();
            _session.Dispose();
            await PostgresAsync($"drop schema {_schema} cascade");
            await SqlServerAsync($"ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_database};", "master");
        }

        // ---- Helpers ----

        // In the test's schema.
        private async Task PostgresAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = _fixture.App.PgHost, Port = _fixture.App.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword,
                Database = AppFixture.Database, SearchPath = $"{_schema}, public", Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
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

        private async Task SqlServerAsync(string sql, string? database = null)
        {
            await using var connection = await OpenSqlServerAsync(database);
            await using var command = new SqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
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

        // Each column as the catalog has it, then the primary key's columns.
        private async Task<string> DefinitionAsync(string table)
        {
            await using var connection = await OpenSqlServerAsync();
            await using var command = new SqlCommand("""
                SELECT STRING_AGG(CONCAT(c.name COLLATE DATABASE_DEFAULT, ' ', t.name COLLATE DATABASE_DEFAULT, ' ', c.max_length, ' ', c.precision, ' ', c.scale, ' ', c.is_nullable, ' ', c.is_identity, ' ', k.key_ordinal, ' ', i.type_desc COLLATE DATABASE_DEFAULT), CHAR(10)) WITHIN GROUP (ORDER BY c.column_id)
                FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                LEFT JOIN sys.indexes i ON i.object_id = c.object_id AND i.is_primary_key = 1
                LEFT JOIN sys.index_columns k ON k.object_id = c.object_id AND k.index_id = i.index_id AND k.column_id = c.column_id
                WHERE c.object_id = OBJECT_ID(@table)
                """, connection);
            command.Parameters.AddWithValue("@table", table);
            return Assert.IsType<string>(await command.ExecuteScalarAsync());
        }

        // The source's rows in shared texts, by its reading half, ordered by the first column.
        private async Task<List<string?[]>> SourceAsync(string table)
        {
            await using var client = await new PostgresProvider().ConnectAsync(new ConnectionSettings
            {
                ServerType = ServerType.PostgreSQL, ServerName = _fixture.App.PgHost, Port = _fixture.App.PgPort,
                UserName = AppFixture.PgUser, Password = AppFixture.PgPassword, DatabaseName = AppFixture.Database
            }, [IPAddress.Loopback], AppFixture.Database);
            await using var source = await client.TransferReader.Open(_schema, table);
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                rows.Add(row);
            }
            return [.. rows.OrderBy(row => int.Parse(row[0]!))];
        }

        // copyId null: the review's body, which is the copy's without it.
        private object Body(string? copyId, string sourceTable, string targetTable, string mode = "Create", string? targetSchema = "dbo", string? targetDatabase = null,
            string? source = null, string? target = null)
        {
            var body = new Dictionary<string, object?>
            {
                ["sourceConnectionId"] = source ?? _postgres, ["sourceDatabase"] = AppFixture.Database, ["sourceSchema"] = _schema, ["sourceTable"] = sourceTable,
                ["targetConnectionId"] = target ?? _sqlServer, ["targetDatabase"] = targetDatabase ?? _database, ["targetSchema"] = targetSchema, ["targetTable"] = targetTable,
                ["mode"] = mode
            };
            if (copyId is not null)
            {
                body["copyId"] = copyId;
            }
            return body;
        }

        // From the table "copied" of SQL Server to the new table "back" of PostgreSQL.
        private object Reversed(string? copyId)
        {
            var body = (Dictionary<string, object?>)Body(copyId, "copied", "back", targetSchema: _schema, targetDatabase: AppFixture.Database, source: _sqlServer, target: _postgres);
            body["sourceDatabase"] = _database;
            body["sourceSchema"] = "dbo";
            return body;
        }

        private async Task<JsonElement> ReviewAsync(string sourceTable, string targetTable, string mode = "Create", string targetSchema = "dbo")
            => await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", Body(null, sourceTable, targetTable, mode, targetSchema)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

        private async Task<(string CopyId, JsonElement Finished)> CopyAsync(string sourceTable, string targetTable, string mode = "Create", string? source = null)
        {
            var copyId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/tableCopy", Body(copyId, sourceTable, targetTable, mode, source: source)).ShouldBeAsync(HttpStatusCode.Accepted);
            return (copyId, await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout));
        }

        private async Task<JsonElement> CompletedAsync(string sourceTable, string targetTable, string mode = "Create")
        {
            var (_, finished) = await CopyAsync(sourceTable, targetTable, mode);
            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
            return finished;
        }

        private static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

        private static string[] Texts(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString()!)];

        // "Loss: The sentence."
        private static string[] Remarks(JsonElement element) => [.. element.GetProperty("remarks").EnumerateArray().Select(remark => $"{Text(remark, "weight")}: {Text(remark, "text")}")];

        private static JsonElement Column(JsonElement review, string name) => review.GetProperty("columns").EnumerateArray().Single(column => Text(column, "name") == name);

        // What the result of a copy says, worked out from its review.
        private static string[] NotesOf(JsonElement review) =>
        [
            .. review.GetProperty("remarks").Strings("text"),
            .. review.GetProperty("columns").EnumerateArray().SelectMany(column => column.GetProperty("remarks").Strings("text").Select(text => $"Column {Text(column, "name")}: {text}"))
        ];

        // ---- A new table ----

        // Name, PostgreSQL's type, SQL Server's, then the ordinary, the smallest and the largest value. A fourth row has NULLs.
        // The name of the text[] column, which has a remark, would end a comment, and then a batch, if the script let it.
        private static readonly (string Name, string Type, string Becomes, string[] Values)[] Types =
        [
            ("i2", "smallint", "smallint", ["7", "-32768", "32767"]),
            ("bo", "boolean", "bit", ["true", "false", "true"]),
            ("i4", "integer", "int", ["0", "-2147483648", "2147483647"]),
            ("i8", "bigint", "bigint", ["0", "-9223372036854775808", "9223372036854775807"]),
            ("de", "numeric", "decimal(38,10)", ["1.500", "-9999999999999999999999999999.9999999999", "9999999999999999999999999999.9999999999"]),
            ("d10", "numeric(10,2)", "decimal(10,2)", ["0.1", "-99999999.99", "99999999.99"]),
            ("f4", "real", "real", ["0.1", "-3.4028235e38", "3.4028235e38"]),
            ("f8", "double precision", "float", ["0.1::float8 + 0.2", "'-0'", "1.7976931348623157e308"]),
            ("te", "text", "nvarchar(max)", [@"E'tab\there\nline\r\\ \\N \U0001F600 漢字 ż '", "''", "repeat('ü', 5000)"]),
            ("v5", "varchar(5)", "nvarchar(5)", ["'a  '", "''", "'漢漢漢漢漢'"]),
            ("c4", "char(4)", "nvarchar(4)", ["'ab'", "''", "'abcd'"]),
            ("na", "name", "nvarchar(63)", ["'n'", "''", "repeat('n', 63)"]),
            ("by", "bytea", "varbinary(max)", [@"'\x00ff0a'", @"'\x'", "decode(repeat('ab', 9000), 'hex')"]),
            ("da", "date", "date", ["'2024-02-29'", "'0001-01-01'", "'9999-12-31'"]),
            ("ti", "time", "time(6)", ["'13:45:07.5'", "'00:00'", "'23:59:59.999999'"]),
            ("ts", "timestamp", "datetime2(6)", ["'2026-12-23 13:45:07.120'", "'0001-01-01'", "'9999-12-31 23:59:59.999999'"]),
            ("tz", "timestamptz(3)", "datetimeoffset(3)", ["'2026-12-23 13:45:07.125+05:30'", "'0001-01-01 00:00+00'", "'9999-12-31 23:59:59.999+00'"]),
            ("uu", "uuid", "uniqueidentifier", ["'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "'00000000-0000-0000-0000-000000000000'", "'ffffffff-ffff-ffff-ffff-ffffffffffff'"]),
            ("js", "json", "nvarchar(max)", ["""'{"b":1.50, "a":2, "b":3}'""", "'null'", "'[]'"]),
            ("jb", "jsonb", "nvarchar(max)", ["""'{"b":1.50, "a":2}'""", "'null'", "'[]'"]),
            ("en", "mood", "nvarchar(63)", ["'ok'", "'sad'", "'ok'"]),
            ("iv", "interval", "nvarchar(max)", ["'1 year -3 days 04:05:06.7'", "'0'", "'178000000 years'"]),
            ("a]b'/*\nGO\nc--*/\"", "text[]", "nvarchar(max)", ["array['a', null, 'q\"r', 'x,y']", "'{}'", "array[repeat('x', 5000)]"]),
            ("ip", "inet", "nvarchar(max)", ["'192.168.1.1'", "'0.0.0.0/0'", "'::1/64'"])
        ];

        private Task MakeAllTypesAsync() => PostgresAsync($"""
            create type mood as enum ('sad', 'ok');
            create table all_types (id int generated by default as identity primary key, {string.Join(", ", Types.Select(type => $"\"{type.Name.Replace("\"", "\"\"")}\" {type.Type}"))}, twice int generated always as (id * 2) stored);
            {string.Concat(Enumerable.Range(0, 3).Select(row => $"insert into all_types values ({row + 1}, {string.Join(", ", Types.Select(type => type.Values[row]))});\n"))}
            insert into all_types (id) values (4);
            analyze all_types;
            """);

        [Fact]
        public async Task A_table_with_every_type_arrives_as_it_was_and_as_the_review_said()
        {
            await MakeAllTypesAsync();
            var expected = await SourceAsync("all_types");

            var review = await ReviewAsync("all_types", "copied");
            Assert.Equal("", await TablesAsync());
            var finished = await CompletedAsync("all_types", "copied");

            Assert.Equal(4, expected.Count);
            Assert.Equal(expected, await StoredAsync("dbo.copied"));

            Assert.Equal(["id", .. Types.Select(type => type.Name), "twice"], review.GetProperty("columns").Strings("name"));
            Assert.Equal(review.GetProperty("columns").Strings("name"), review.GetProperty("columns").Strings("targetName"));
            Assert.Equal(["int", .. Types.Select(type => type.Becomes), "int"], review.GetProperty("columns").Strings("targetType"));
            Assert.Null(Text(review, "blocker"));
            Assert.Empty(Remarks(review));
            Assert.StartsWith("The new table doesn't get the source's defaults, indexes,", Text(review, "notInNewTable"));
            Assert.Equal("numeric(10,2)", Text(Column(review, "d10"), "sourceType"));
            Assert.Empty(Remarks(Column(review, "d10")));
            Assert.Null(Text(Column(review, "i4"), "canStop"));
            Assert.Equal("The copy stops if a number is NaN.", Text(Column(review, "d10"), "canStop"));
            Assert.Equal("The copy stops if a number is NaN, infinite or closer to zero than 2.3E-308.", Text(Column(review, "f8"), "canStop"));
            Assert.Equal(["Fact: The blanks that fill up a char are left out."], Remarks(Column(review, "c4")));
            Assert.Equal(["Fact: Copied as text."], Remarks(Column(review, "iv")));

            Assert.Equal(4, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Empty(finished.GetProperty("skippedColumns").EnumerateArray());
            Assert.Equal(NotesOf(review), Texts(finished.GetProperty("notes")));
            Assert.Contains("Column iv: Copied as text.", Texts(finished.GetProperty("notes")));
        }

        [Fact]
        public async Task The_reviews_script_makes_the_same_table_as_the_copy()
        {
            await MakeAllTypesAsync();
            await CompletedAsync("all_types", "copied");

            var script = Text(await ReviewAsync("all_types", "scripted"), "script")!;
            var run = await SqlServerAppFixture.RunAsync(_session, _sqlServer, script, _hub, _database);

            Assert.True(Text(run.Finished, "status") == "Completed", $"The script failed: {Text(run.Finished, "error")}\n{script}");
            Assert.Equal("copied,scripted", await TablesAsync());
            Assert.Equal(await DefinitionAsync("dbo.copied"), await DefinitionAsync("dbo.scripted"));
            Assert.StartsWith($"-- The table {_schema}.all_types of PostgreSQL, made for Microsoft SQL Server. This makes the table without its rows.\n-- The new table doesn't get", script);
            Assert.Contains("\n-- Column c4: The blanks that fill up a char are left out.\n", script);
        }

        [Fact]
        public async Task Progress_is_told_as_for_every_copy()
        {
            await PostgresAsync("create table t as select g as id from generate_series(1, 50) g; analyze t;");

            var (copyId, finished) = await CopyAsync("t", "t");

            Assert.Equal("Completed", Text(finished, "status"));
            var first = _hub.CopyProgress(copyId)[0];
            Assert.Equal((0L, 50L), (first.GetProperty("rowsCopied").GetInt64(), first.GetProperty("estimatedRows").GetInt64()));
            Assert.Equal("TableCopyFinished", _hub.CopyArrival(copyId)[^1]);
            Assert.Single(_hub.CopyArrival(copyId), "TableCopyFinished");
        }

        [Fact]
        public async Task What_blocks_the_copy_is_in_the_review_and_ends_the_copy()
        {
            await PostgresAsync("create table t (id int primary key, v text); insert into t values (1, 'x');");
            await SqlServerAsync("CREATE TABLE dbo.taken (id int);");

            var taken = await ReviewAsync("t", "taken");
            var blocker = $"Something named dbo.taken already exists in {_database}. Choose another name, or add the rows to it if it is a table.";
            Assert.Equal(blocker, Text(taken, "blocker"));
            Assert.Contains($"Blocks: {blocker}", Remarks(taken));
            // Still there, to be changed and run by hand.
            Assert.Contains($"\n-- Copy Table can't do this. {blocker}\n", Text(taken, "script"));
            Assert.Contains("CREATE TABLE [dbo].[taken]", Text(taken, "script"));
            var (_, finished) = await CopyAsync("t", "taken");
            Assert.Equal(("Failed", blocker), (Text(finished, "status"), Text(finished, "error")));

            Assert.Contains("128", Text(await ReviewAsync("t", new string('x', 129)), "blocker"));
            Assert.Equal($"Schema nowhere does not exist in {_database}.", Text(await ReviewAsync("t", "t", targetSchema: "nowhere"), "blocker"));
            Assert.Equal("taken", await TablesAsync());
        }

        [Fact]
        public async Task Without_a_column_to_copy_there_is_no_script()
        {
            await PostgresAsync("create table bare ();");

            var review = await ReviewAsync("bare", "bare");

            Assert.Equal("No column of the table can be copied.", Text(review, "blocker"));
            Assert.Null(Text(review, "script"));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Rows_are_added_to_an_existing_table()
        {
            await PostgresAsync("create table t (id int primary key, \"Name\" varchar(20), amount bigint, extra text); insert into t values (1, 'a', 5, 'x'), (2, null, -7, null);");
            await SqlServerAsync("CREATE TABLE dbo.t (id bigint PRIMARY KEY, name nvarchar(10), amount int, more int DEFAULT 3); INSERT dbo.t VALUES (0, N'z', 0, 0);");

            var review = await ReviewAsync("t", "t", "Append");
            var finished = await CompletedAsync("t", "t", "Append");

            Assert.Equal([["0", "z", "0", "0"], ["1", "a", "5", "3"], ["2", null, "-7", "3"]], await StoredAsync("dbo.t"));
            Assert.Null(Text(review, "blocker"));
            Assert.Null(Text(review, "script"));
            Assert.Null(Text(review, "notInNewTable"));
            Assert.Equal(("name", "nvarchar(10)"), (Text(Column(review, "Name"), "targetName"), Text(Column(review, "Name"), "targetType")));
            Assert.Equal("The copy stops if a number is beyond int.", Text(Column(review, "amount"), "canStop"));
            var extra = Column(review, "extra");
            Assert.Equal((null, null), (Text(extra, "targetName"), Text(extra, "targetType")));
            Assert.Equal(["Loss: Not copied: the target has no column of that name."], Remarks(extra));
            Assert.Equal(["extra"], Texts(finished.GetProperty("skippedColumns")));
            Assert.Empty(finished.GetProperty("notes").EnumerateArray());
        }

        [Fact]
        public async Task A_pair_that_never_fits_blocks_the_copy()
        {
            await PostgresAsync("create table t (id int, data bytea); insert into t values (1, '\\x00');");
            await SqlServerAsync("CREATE TABLE dbo.t (id int, data int);");
            const string blocker = "Column data: Its values can't go into the target's column, which is int.";

            Assert.Equal(blocker, Text(await ReviewAsync("t", "t", "Append"), "blocker"));
            var (_, finished) = await CopyAsync("t", "t", "Append");

            Assert.Equal(("Failed", blocker), (Text(finished, "status"), Text(finished, "error")));
            Assert.Empty(await StoredAsync("dbo.t"));
        }

        // ---- What stops a copy ----

        // The user gets the row's key and the value, the log neither.
        [Theory]
        // The source can't say it.
        [InlineData("date", "'infinity'", "it isn't a date from 0001-01-01 to 9999-12-31", "infinity")]
        // The target can't hold it.
        [InlineData("numeric", "98765432109876543210987654321", null, "98765432109876543210987654321")]
        public async Task A_value_that_does_not_fit_stops_the_copy_and_is_not_logged(string type, string value, string? problem, string shown)
        {
            var key = $"secret-{Guid.NewGuid():N}";
            await PostgresAsync($"create table t (v {type}, id text primary key); insert into t values (null, 'first'), ({value}, '{key}');");
            await SqlServerAsync("CREATE TABLE dbo.existing (v date NULL, id nvarchar(100));");
            Assert.StartsWith("The copy stops if ", Text(Column(await ReviewAsync("t", "t"), "v"), "canStop"));

            var (copyId, finished) = await CopyAsync("t", "t");

            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal(JsonValueKind.Null, finished.GetProperty("errorCode").ValueKind);
            Assert.StartsWith($"The row with id = {key}, column v: {problem}", Text(finished, "error"));
            Assert.EndsWith($"The value is \"{shown}\".", Text(finished, "error"));
            Assert.Equal("existing", await TablesAsync());
            var log = _fixture.App.Factory.Log;
            Assert.Contains("TransferValueException: Row 2, column v:", Assert.Single(log.With($"Table copy {copyId}")));
            Assert.DoesNotContain(shown, Assert.Single(log.With(copyId)));
            Assert.Empty(log.With(key));
        }

        // Each server's error in its own form, whichever of the two it comes from.
        [Fact]
        public async Task Errors_of_both_servers_are_described()
        {
            var user = $"cross_{Guid.NewGuid():N}";
            await PostgresAsync($"""
                create role {user} login password 'Cross-types-1';
                grant usage on schema {_schema} to {user};
                create table hidden (id int); insert into hidden values (1), (2);
                alter table hidden enable row level security; create policy p on hidden to {user} using (1 / (id - 2) <> 0);
                grant select on hidden to {user};
                create table twice (v varchar(5) primary key); insert into twice values ('a'), ('A');
                """);
            try
            {
                var limited = await (await _session.Client.PostAsJsonAsync("/api/databaseConnection/connect", new
                {
                    serverType = "PostgreSQL", serverName = _fixture.App.PgHost, port = _fixture.App.PgPort, userName = user, password = "Cross-types-1", databaseName = AppFixture.Database
                }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

                var (_, source) = await CopyAsync("hidden", "t", source: Text(limited, "connectionId"));
                var (_, target) = await CopyAsync("twice", "t");

                Assert.Equal(("Failed", "Failed"), (Text(source, "status"), Text(target, "status")));
                Assert.StartsWith("22012: division by zero", Text(source, "error"));
                Assert.StartsWith("Msg 1505, Level 16", Text(target, "error"));
                Assert.Equal("", await TablesAsync());
            }
            finally
            {
                await PostgresAsync($"drop owned by {user}; drop role {user};");
            }
        }

        [Theory]
        [InlineData("stop")]
        [InlineData("disconnect the source")]
        [InlineData("disconnect the target")]
        public async Task Stop_or_a_disconnect_ends_a_running_copy_and_leaves_no_table(string how)
        {
            await PostgresAsync("create table big as select g as id, repeat('x', 100) as v from generate_series(1, 2000000) g; alter table big add primary key (id);");
            var copyId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/tableCopy", Body(copyId, "big", "big")).ShouldBeAsync(HttpStatusCode.Accepted);
            Assert.NotNull(await _hub.WaitForCopyProgressAsync(copyId, progress => progress.GetProperty("rowsCopied").GetInt64() > 0, CopyTimeout));

            await (how == "stop" ? _session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", null).ShouldBeAsync(HttpStatusCode.NoContent)
                : _session.Client.PostAsync($"/api/databaseConnection/disconnect/{(how.EndsWith("source") ? _postgres : _sqlServer)}", null).ShouldBeAsync(HttpStatusCode.OK));

            Assert.Equal("Cancelled", Text(await _hub.WaitForCopyFinishedAsync(copyId, StopTimeout), "status"));
            Assert.Equal("", await TablesAsync());
            // The source is let go: its transaction would hold the table's lock.
            await PostgresAsync("set lock_timeout = '3s'; drop table big;");
        }

        // ---- The requests ----

        [Fact]
        public async Task The_same_request_twice_copies_once()
        {
            await PostgresAsync("create table t (id int); insert into t values (1), (2);");
            await SqlServerAsync("CREATE TABLE dbo.t (id int);");
            var copyId = Guid.NewGuid().ToString();
            var key = Guid.NewGuid().ToString();

            for (var i = 0; i < 2; i++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tableCopy") { Content = JsonContent.Create(Body(copyId, "t", "t", "Append")) };
                request.Headers.Add("Idempotency-Key", key);
                Assert.Equal(copyId, Text(await (await _session.Client.SendAsync(request).ShouldBeAsync(HttpStatusCode.Accepted)).JsonAsync(), "id"));
                Assert.Equal("Completed", Text(await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout), "status"));
            }

            // A second copy would begin only after its answer.
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.Equal([["1"], ["2"]], await StoredAsync("dbo.t"));
            Assert.Single(_hub.CopyArrival(copyId), "TableCopyFinished");
        }

        [Fact]
        public async Task A_review_that_makes_no_sense_is_refused()
        {
            await PostgresAsync("create table t (id int);");
            var gone = Guid.NewGuid().ToString();
            async Task<JsonElement> RefusedAsync(object body, HttpStatusCode status = HttpStatusCode.BadRequest)
                => await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", body).ShouldBeAsync(status)).JsonAsync();

            Assert.Contains("Only a copy to another database type has a review.", Text(await RefusedAsync(Body(null, "t", "t", target: _postgres)), "message"));
            Assert.Contains("TargetTable is required.", Text(await RefusedAsync(Body(null, "t", " ")), "message"));
            Assert.Contains("Mode must be Create or Append.", Text(await RefusedAsync(new Dictionary<string, object?>((Dictionary<string, object?>)Body(null, "t", "t")) { ["mode"] = 7 }), "message"));

            foreach (var body in new[] { Body(null, "t", "t", source: gone), Body(null, "t", "t", target: gone) })
            {
                var answer = await RefusedAsync(body);
                Assert.Equal(("NotConnected", gone), (Text(answer, "code"), Text(answer, "connectionId")));
            }

            Assert.Equal($"Table {_schema}.missing was not found.", Text(await RefusedAsync(Body(null, "missing", "t"), HttpStatusCode.NotFound), "message"));
            Assert.Equal("Table dbo.missing was not found.", Text(await RefusedAsync(Body(null, "t", "missing", "Append"), HttpStatusCode.NotFound), "message"));
            Assert.StartsWith("Msg 4060", Text(await RefusedAsync(Body(null, "t", "t", targetDatabase: "no_such_database")), "message"));
        }

        // There and back again: SQL Server's table has the values as its own types or as text, and PostgreSQL gets the same back.
        [Fact]
        public async Task A_table_with_every_type_comes_back_from_SQL_Server_as_it_was()
        {
            await MakeAllTypesAsync();
            await CompletedAsync("all_types", "copied");

            var review = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", Reversed(null)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var copyId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/tableCopy", Reversed(copyId)).ShouldBeAsync(HttpStatusCode.Accepted);
            var finished = await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);

            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
            Assert.Equal(await SourceAsync("all_types"), await SourceAsync("back"));
            Assert.Null(Text(review, "blocker"));
            Assert.Equal(NotesOf(review), Texts(finished.GetProperty("notes")));
            Assert.Equal("timestamp(3) with time zone", Text(Column(review, "tz"), "targetType"));
            Assert.Contains("Loss: PostgreSQL keeps the moment, not the offset it was written in.", Remarks(Column(review, "tz")));
            // The script makes the table too, once the name is free.
            await PostgresAsync($"drop table back; {Text(review, "script")}");
        }

        // Each source counts in tens and is a deleted row ahead. The new table goes on after the highest row it has.
        [Fact]
        public async Task A_table_goes_on_numbering_there_and_back()
        {
            await PostgresAsync("""
                create table numbered (id int generated always as identity (start 100 increment 10) primary key, v text);
                insert into numbered (v) values ('a'), ('b'), ('gone');
                delete from numbered where v = 'gone';
                """);
            const string Steps = "Loss: The source numbers this column in steps of 10, which isn't copied.";

            var review = await ReviewAsync("numbered", "copied");
            await CompletedAsync("numbered", "copied");
            await SqlServerAsync("INSERT dbo.copied (v) VALUES (N'c')");

            Assert.Equal([["100", "a"], ["110", "b"], ["111", "c"]], await StoredAsync("dbo.copied"));
            Assert.Equal([Steps, "Fact: SQL Server numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."], Remarks(Column(review, "id")));

            await SqlServerAsync("DROP TABLE dbo.copied; CREATE TABLE dbo.copied (id bigint IDENTITY(100, 10) PRIMARY KEY, v nvarchar(9)); INSERT dbo.copied (v) VALUES (N'a'), (N'b'), (N'gone'); DELETE dbo.copied WHERE v = N'gone';");
            review = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", Reversed(null)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var copyId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/tableCopy", Reversed(copyId)).ShouldBeAsync(HttpStatusCode.Accepted);
            Assert.Equal("Completed", Text(await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout), "status"));
            await PostgresAsync("insert into back (v) values ('c')");

            Assert.Equal([["100", "a"], ["110", "b"], ["111", "c"]], await SourceAsync("back"));
            Assert.Equal([Steps, "Fact: PostgreSQL numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."], Remarks(Column(review, "id")));
        }

        // The public demo's guests: their databases' users can only read, and the review is what they get.
        [Fact]
        public async Task A_review_needs_no_right_to_write()
        {
            var reader = $"reader_{Guid.NewGuid():N}";
            const string password = "Read-only-1";
            await PostgresAsync($"create table t (id int primary key, v text); create role {reader} login password '{password}'; grant usage on schema {_schema} to {reader}; grant select on t to {reader}");
            await SqlServerAsync($"CREATE TABLE copied (id int PRIMARY KEY, v nvarchar(20)); CREATE LOGIN {reader} WITH PASSWORD = '{password}'; CREATE USER {reader} FOR LOGIN {reader}; ALTER ROLE db_datareader ADD MEMBER {reader}");
            try
            {
                var postgres = await _fixture.ConnectAsync(_session, new
                {
                    serverType = "PostgreSQL", serverName = _fixture.App.PgHost, port = _fixture.App.PgPort, userName = reader, password, databaseName = AppFixture.Database
                });
                var sqlServer = await _fixture.ConnectAsync(_session, _fixture.ConnectBody(reader, password, _database));
                var back = (Dictionary<string, object?>)Reversed(null);
                back["sourceConnectionId"] = sqlServer;
                back["targetConnectionId"] = postgres;

                foreach (var body in new[] { Body(null, "t", "t_copy", source: postgres, target: sqlServer), back })
                {
                    var review = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/review", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                    Assert.Null(Text(review, "blocker"));
                    Assert.Contains("CREATE TABLE", Text(review, "script"));
                }
            }
            finally
            {
                // SQL Server's login stays: the app's connections use it, and it can do nothing once the test's database is gone.
                await PostgresAsync($"drop owned by {reader}; drop role {reader}");
            }
        }

        [Fact]
        public async Task A_demo_guest_gets_the_review_and_not_the_copy()
        {
            var demo = _fixture.Demo;
            using var guest = await demo.NewGuestAsync();
            async Task<string> ConnectAsync(string query)
                => Text(await (await guest.Client.PostAsync($"/api/demo/connect{query}", null).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync(), "connectionId")!;
            var postgres = await ConnectAsync("");
            var sqlServer = await ConnectAsync("?serverType=MS%20SQL%20Server");
            var table = $"guest_{Guid.NewGuid():N}";
            await using (var hub = await guest.ListenAsync())
            {
                // The tests' guest may write, so a copy that isn't refused would make the table.
                Assert.Equal("Completed", Text((await guest.RunAsync(postgres, $"create table {table} (id int primary key, v text)", hub)).Finished, "status"));
            }
            object Copy(string? copyId)
            {
                var body = (Dictionary<string, object?>)Body(copyId, table, table, targetDatabase: SqlServerAppFixture.Database, source: postgres, target: sqlServer);
                body["sourceSchema"] = "public";
                return body;
            }

            var review = await (await guest.Client.PostAsJsonAsync("/api/tableCopy/review", Copy(null)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Null(Text(review, "blocker"));
            Assert.Contains($"CREATE TABLE [dbo].[{table}]", Text(review, "script"));
            var refused = await guest.Client.PostAsJsonAsync("/api/tableCopy", Copy(Guid.NewGuid().ToString())).ShouldBeAsync(HttpStatusCode.Forbidden);
            Assert.Equal("Not available in the demo.", await refused.ErrorMessageAsync());
        }
    }
}

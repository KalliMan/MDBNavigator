using MDBNavigator.API.Tests.Infrastructure;
using Npgsql;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Copy Tables from PostgreSQL to MySQL: the review of several tables, and their copy. What the types become is in
    // PostgresToMySqlCopyTests.
    [Collection(MySqlCollection.Name)]
    public class TableCopyBatchAcrossTypesTests : IAsyncLifetime
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);

        private readonly MySqlAppFixture _fixture;
        private readonly MySqlCopyServer _server;
        // The source's schema and the target's database.
        private readonly string _name = $"batch_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _postgres = "";
        private string _target = "";

        public TableCopyBatchAcrossTypesTests(MySqlAppFixture fixture)
        {
            _fixture = fixture;
            _server = new MySqlCopyServer(fixture.Host, fixture.Port, fixture.IsMariaDb);
        }

        public async Task InitializeAsync()
        {
            await _server.ExecAsync("", $"CREATE DATABASE {_name} CHARACTER SET utf8mb4");
            await _server.ExecAsync("", $"CREATE TABLE {_name}.taken (id int)");
            // An interval becomes text, which the review has to say.
            await PostgresAsync($"""
                create schema {_name}; set search_path to {_name};
                create table good (id int primary key, v text); insert into good values (1, 'x'), (2, 'y');
                create table lossy (id int primary key, i interval); insert into lossy values (1, '1 day');
                create table taken (id int);
                """);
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

        private async Task PostgresAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = _fixture.App.PgHost, Port = _fixture.App.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword,
                Database = AppFixture.Database, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private Dictionary<string, object?> Body(params string[] tables) => new()
        {
            ["sourceConnectionId"] = _postgres, ["sourceDatabase"] = AppFixture.Database, ["sourceSchema"] = _name,
            ["targetConnectionId"] = _target, ["targetDatabase"] = _name, ["targetSchema"] = _name, ["tables"] = tables
        };

        private async Task<JsonElement[]> ReviewAsync(params string[] tables)
            => [.. (await (await _session.Client.PostAsJsonAsync("/api/tableCopy/batch/review", Body(tables)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync())
                .GetProperty("tables").EnumerateArray()];

        private static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

        // The remarks of all columns, with their column's name as the result of a copy has it.
        private static string[] ColumnNotes(JsonElement review)
            => [.. review.GetProperty("columns").EnumerateArray().SelectMany(column =>
                column.GetProperty("remarks").Strings("text").Select(text => $"Column {Text(column, "name")}: {text}"))];

        [Fact]
        public async Task A_review_has_every_table_in_order_and_says_which_one_cannot_be_copied()
        {
            var tables = await ReviewAsync("lossy", "taken");

            Assert.Equal(["lossy", "taken"], tables.Select(table => Text(table, "table")));
            Assert.All(tables, table => Assert.Null(Text(table, "error")));
            var lossy = tables[0].GetProperty("review");
            Assert.Null(Text(lossy, "blocker"));
            Assert.NotEmpty(ColumnNotes(lossy));
            Assert.NotNull(Text(lossy, "notInNewTable"));
            Assert.False(string.IsNullOrEmpty(Text(tables[1].GetProperty("review"), "blocker")));
        }

        [Fact]
        public async Task A_table_that_cannot_be_reviewed_does_not_end_the_review()
        {
            var tables = await ReviewAsync("missing", "good");

            Assert.Equal($"Table {_name}.missing was not found.", Text(tables[0], "error"));
            Assert.Equal(JsonValueKind.Null, tables[0].GetProperty("review").ValueKind);
            Assert.Null(Text(tables[1], "error"));
            Assert.Null(Text(tables[1].GetProperty("review"), "blocker"));
        }

        [Fact]
        public async Task A_review_that_makes_no_sense_is_refused()
        {
            async Task<JsonElement> RefusedAsync(Dictionary<string, object?> body)
                => await (await _session.Client.PostAsJsonAsync("/api/tableCopy/batch/review", body).ShouldBeAsync(HttpStatusCode.BadRequest)).JsonAsync();

            var sameType = Body("good");
            sameType["targetConnectionId"] = await _session.ConnectAsync();
            Assert.Contains("Only a copy to another database type has a review.", Text(await RefusedAsync(sameType), "message"));
            Assert.Contains("Pick at least one table.", Text(await RefusedAsync(Body()), "message"));

            // A connection that is gone is the request's error, not each table's.
            var gone = Guid.NewGuid().ToString();
            var notConnected = Body("good");
            notConnected["targetConnectionId"] = gone;
            var answer = await RefusedAsync(notConnected);
            Assert.Equal(("NotConnected", gone), (Text(answer, "code"), Text(answer, "connectionId")));
        }

        [Fact]
        public async Task A_review_for_adding_the_rows_lists_what_the_target_lacks_as_skipped()
        {
            await _server.ExecAsync("", $"CREATE TABLE {_name}.good (id int PRIMARY KEY)");
            var body = Body("good");
            body["mode"] = "Append";

            var answer = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/batch/review", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            var review = answer.GetProperty("tables")[0].GetProperty("review");
            Assert.Null(Text(review, "blocker"));
            Assert.Null(Text(review, "notInNewTable"));
            Assert.Null(Text(review, "script"));
            var skipped = review.GetProperty("columns").EnumerateArray().Single(column => Text(column, "name") == "v");
            Assert.Null(Text(skipped, "targetName"));
            Assert.NotEmpty(skipped.GetProperty("remarks").EnumerateArray());
        }

        [Fact]
        public async Task The_rows_of_two_tables_are_replaced_with_their_notes()
        {
            await _server.ExecAsync("", $"CREATE TABLE {_name}.good (id int PRIMARY KEY, v text); INSERT INTO {_name}.good VALUES (9, 'old')");
            await _server.ExecAsync("", $"CREATE TABLE {_name}.lossy (id int PRIMARY KEY, i text); INSERT INTO {_name}.lossy VALUES (9, 'old')");
            var body = Body("good", "lossy");
            body["mode"] = "Replace";
            body["copyId"] = Guid.NewGuid().ToString();

            await _session.Client.PostAsJsonAsync("/api/tableCopy/batch", body).ShouldBeAsync(HttpStatusCode.Accepted);

            var finished = await _hub.WaitForCopyBatchFinishedAsync((string)body["copyId"]!, CopyTimeout);
            Assert.Equal(("Completed", "Deleted"), (Text(finished, "status"), Text(finished, "oldRows")));
            Assert.Equal([2L, 1L], finished.GetProperty("tables").EnumerateArray().Select(table => table.GetProperty("rowsCopied").GetInt64()));
            Assert.NotEmpty(finished.GetProperty("tables")[1].GetProperty("notes").EnumerateArray());
            Assert.Equal("2", await _server.TextAsync("", $"SELECT COUNT(*) FROM {_name}.good"));
            Assert.Equal("1", await _server.TextAsync("", $"SELECT COUNT(*) FROM {_name}.lossy"));
        }

        [Fact]
        public async Task The_tables_are_copied_and_their_notes_are_in_the_result()
        {
            var review = (await ReviewAsync("lossy"))[0].GetProperty("review");
            var copyId = Guid.NewGuid().ToString();

            await _session.Client.PostAsJsonAsync("/api/tableCopy/batch", new Dictionary<string, object?>(Body("good", "lossy")) { ["copyId"] = copyId })
                .ShouldBeAsync(HttpStatusCode.Accepted);

            var finished = await _hub.WaitForCopyBatchFinishedAsync(copyId, CopyTimeout);
            Assert.Equal("Completed", Text(finished, "status"));
            var tables = finished.GetProperty("tables");
            Assert.Equal([2L, 1L], tables.EnumerateArray().Select(table => table.GetProperty("rowsCopied").GetInt64()));
            var notes = tables[1].GetProperty("notes").EnumerateArray().Select(note => note.GetString()!).ToArray();
            Assert.All(ColumnNotes(review), note => Assert.Contains(note, notes));
            Assert.Equal("2", await _server.TextAsync("", $"SELECT COUNT(*) FROM {_name}.good"));
            Assert.Equal("1", await _server.TextAsync("", $"SELECT COUNT(*) FROM {_name}.lossy"));
        }
    }
}

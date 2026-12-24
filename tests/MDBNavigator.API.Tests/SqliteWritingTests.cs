using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Scripts and Edit Data in an app whose users may change the files (Sqlite:AllowWrites). It has a folder of its own, so the other tests' files
    // stay as they are. The rules of values and statements are in the provider's unit tests; here are the way through the API and two users.
    [Collection(SqliteCollection.Name)]
    public sealed class SqliteWritingTests : IAsyncLifetime
    {
        private const string Database = "shop.db";

        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mdbnav-tests-sqlite-writing-");
        private readonly SqliteAppFixture _readOnly;
        private ApiFactory _factory = null!;

        public SqliteWritingTests(SqliteAppFixture readOnly) => _readOnly = readOnly;

        private string File => Path.Combine(_folder.FullName, Database);

        public Task InitializeAsync()
        {
            SqliteAppFixture.CreateDatabase(File, "create table item(id integer primary key, name text not null, extra); insert into item values (1, 'one', 5), (2, 'two', '5'), (3, 'three', null);");
            _factory = new ApiFactory(new Dictionary<string, string> { ["Sqlite:Folder"] = _folder.FullName, ["Sqlite:AllowWrites"] = "true" });
            _ = _factory.Server;
            return Task.CompletedTask;
        }

        public async Task DisposeAsync()
        {
            await _factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            System.IO.File.Delete(_factory.AppDbPath);
            _folder.Delete(recursive: true);
        }

        private sealed record User(HttpClient Client, string ConnectionId)
        {
            public Task<HttpResponseMessage> PostAsync(string action, object body) => Client.PostAsJsonAsync($"/api/tableData/{action}/{ConnectionId}", body);
            public Task<HttpResponseMessage> RowsAsync(string? filter = null, string table = "item") => PostAsync("rows", new { database = Database, schema = "main", table, filter });
            public Task<HttpResponseMessage> ApplyAsync(params object[] changes) => PostAsync("apply", new { database = Database, schema = "main", table = "item", changes });
        }

        private static async Task<User> NewUserAsync(ApiFactory factory)
        {
            var client = await SqliteAppFixture.NewUserAsync(factory);
            return new User(client, await SqliteAppFixture.ConnectAsync(client));
        }

        private string Dump()
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = File, Pooling = false }.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "select group_concat(id || ' ' || name || ' ' || quote(extra), ', ') from item";
            return (string)command.ExecuteScalar()!;
        }

        private static object Rename(string id, string from, string to)
            => new { kind = "Update", key = new[] { id }, cells = new[] { new { column = "name", value = to, original = from } } };

        [Fact]
        public async Task Editing_is_offered_only_where_the_files_may_be_changed()
        {
            async Task<string?[]> FeaturesAsync(ApiFactory factory)
            {
                using var client = await SqliteAppFixture.NewUserAsync(factory);
                var connected = await (await client.PostAsJsonAsync("/api/databaseConnection/connect", SqliteAppFixture.ConnectBody()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                return connected.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()).ToArray();
            }
            Assert.Contains("EditData", await FeaturesAsync(_factory));
            Assert.DoesNotContain("EditData", await FeaturesAsync(_readOnly.Factory));

            var user = await NewUserAsync(_readOnly.Factory);
            var refused = await user.PostAsync("rows", new { database = SqliteAppFixture.Database, schema = "main", table = "customer" }).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("Not available for SQLite.", await refused.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_script_changes_the_file()
        {
            var run = await SqliteAppFixture.RunAsync(_factory, "insert into item values (4, 'four', x'00'); update item set extra = 1 where id < 3; pragma user_version = 3", Database);
            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            Assert.Equal("1 one 1, 2 two 1, 3 three NULL, 4 four X'00'", Dump());

            run = await SqliteAppFixture.RunAsync(_factory, "insert into item values (5, 'five', 5); insert into item values (1, 'again', 5)", Database);
            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.EndsWith("5 five 5", Dump());

            run = await SqliteAppFixture.RunAsync(_factory, "attach 'other.db' as o", Database);
            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Equal([Database], _folder.EnumerateFiles().Select(file => file.Name));
        }

        [Fact]
        public async Task Two_users_change_the_same_row()
        {
            var first = await NewUserAsync(_factory);
            var second = await NewUserAsync(_factory);

            var loaded = await (await first.RowsAsync("id < 3").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.True(loaded.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Equal(["5", "'5'"], loaded.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("values")[2].GetString()));
            var change = Rename("1", "one", "first");
            var script = await (await first.PostAsync("script", new { database = Database, schema = "main", table = "item", changes = new[] { change } }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Contains("UPDATE \"item\" SET \"name\" = 'first'\nWHERE \"id\" = 1\n  AND \"name\" = 'one';", script.GetProperty("script").GetString());

            var saved = await (await first.ApplyAsync(change).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.True(saved.GetProperty("applied").GetBoolean(), saved.ToString());
            var late = await (await second.ApplyAsync(Rename("2", "two", "2nd"), Rename("1", "one", "mine")).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.False(late.GetProperty("applied").GetBoolean());
            Assert.Equal(1, late.GetProperty("failedChange").GetInt32());
            Assert.StartsWith("The row was changed or deleted since it was loaded, or a trigger of the table left it out.", late.GetProperty("error").GetString());
            Assert.Equal("1 first 5, 2 two '5', 3 three NULL", Dump());
        }

        [Fact]
        public async Task An_error_of_the_file_comes_with_its_hint()
        {
            var user = await NewUserAsync(_factory);
            using var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = File, Pooling = false }.ConnectionString);
            other.Open();
            SqliteAppFixture.Run(other, "begin immediate; insert into item values (9, 'nine', 9)");
            var refused = await user.ApplyAsync(Rename("1", "one", "first")).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("Error 5: database is locked\nHINT: Another program or user is reading or changing this file. Try again in a moment.", await refused.ErrorMessageAsync());
            SqliteAppFixture.Run(other, "rollback");

            var failed = await (await user.ApplyAsync(new { kind = "Insert", cells = new[] { new { column = "extra", value = "1" } } }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal((0, "Error 1299: NOT NULL constraint failed: item.name"), (failed.GetProperty("failedChange").GetInt32(), failed.GetProperty("error").GetString()));
            Assert.Equal("The filter must be one condition, without a semicolon.",
                await (await user.RowsAsync("1 = 1; delete from item").ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
            await user.RowsAsync(table: "nosuch").ShouldBeAsync(HttpStatusCode.NotFound);
            Assert.Equal("1 one 5, 2 two '5', 3 three NULL", Dump());
        }
    }
}

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // One place of a copy: a connection of the app's, and what the request names in it.
    internal sealed record CopyEnd(string ConnectionId, string Database, string Schema);

    // An app of its own with a folder of SQLite files that may be changed, a new user in it and that user's hub, for the tests of the table copy.
    internal sealed class SqliteCopyApp : IAsyncDisposable
    {
        internal const string Database = "shop.db";
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);

        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mdbnav-tests-sqlite-copy-");

        private SqliteCopyApp()
        {
        }

        internal ApiFactory Factory { get; private set; } = null!;
        internal HttpClient Client { get; private set; } = null!;
        internal HubListener Hub { get; private set; } = null!;
        // The file shop.db, which is empty.
        internal CopyEnd Sqlite { get; private set; } = null!;

        // settings and configureServices: a test's own, as ApiFactory takes them.
        internal static async Task<SqliteCopyApp> StartAsync(bool allowWrites = true, string setup = "", IReadOnlyDictionary<string, string>? settings = null,
            Action<IServiceCollection>? configureServices = null)
        {
            var app = new SqliteCopyApp();
            app.Exec($"pragma user_version = 1; {setup}");
            var all = new Dictionary<string, string>(settings ?? new Dictionary<string, string>())
            {
                ["Sqlite:Folder"] = app._folder.FullName, ["Sqlite:AllowWrites"] = allowWrites ? "true" : "false"
            };
            app.Factory = new ApiFactory(all, configureServices);
            app.Client = await SqliteAppFixture.NewUserAsync(app.Factory);
            app.Hub = await SqliteAppFixture.ListenAsync(app.Factory, app.Client);
            app.Sqlite = new CopyEnd(await SqliteAppFixture.ConnectAsync(app.Client), Database, "main");
            return app;
        }

        public async ValueTask DisposeAsync()
        {
            await Hub.DisposeAsync();
            Client.Dispose();
            await Factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            File.Delete(Factory.AppDbPath);
            _folder.Delete(recursive: true);
        }

        // ---- The files ----

        internal string PathOf(string database = Database) => Path.Combine(_folder.FullName, database);

        internal void Exec(string sql, string database = Database) => SqliteAppFixture.CreateDatabase(PathOf(database), sql);

        // The first column of the first row, "" for none.
        internal string Ask(string sql, string database = Database)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = PathOf(database), Pooling = false }.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar()?.ToString() ?? "";
        }

        internal string Tables(string database = Database) => Ask("select coalesce(group_concat(name order by name), '') from sqlite_schema where type = 'table' and name not like 'sqlite%'", database);

        // Every value of a table with its kind, as a line for each row.
        internal string Values(string table, string database = Database)
        {
            var columns = Ask($"select group_concat('typeof(\"' || name || '\") || '' '' || coalesce(quote(\"' || name || '\"), '''')', ' || ''|'' || ' order by cid) from pragma_table_info('{table}')", database);
            return Ask($"select group_concat(line, char(10)) from (select {columns} line from \"{table}\" order by 1)", database);
        }

        // ---- The API ----

        internal async Task<string> ConnectAsync(object body)
            => Text(await (await Client.PostAsJsonAsync("/api/databaseConnection/connect", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync(), "connectionId")!;

        private static Dictionary<string, object?> Body(CopyEnd from, string table, CopyEnd to, string target, string mode) => new()
        {
            ["sourceConnectionId"] = from.ConnectionId, ["sourceDatabase"] = from.Database, ["sourceSchema"] = from.Schema, ["sourceTable"] = table,
            ["targetConnectionId"] = to.ConnectionId, ["targetDatabase"] = to.Database, ["targetSchema"] = to.Schema, ["targetTable"] = target, ["mode"] = mode
        };

        internal Task<HttpResponseMessage> PostReviewAsync(CopyEnd from, string table, CopyEnd to, string target, string mode = "Create")
            => Client.PostAsJsonAsync("/api/tableCopy/review", Body(from, table, to, target, mode));

        internal async Task<JsonElement> ReviewAsync(CopyEnd from, string table, CopyEnd to, string target, string mode = "Create")
            => await (await PostReviewAsync(from, table, to, target, mode).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

        internal async Task<string> StartCopyAsync(CopyEnd from, string table, CopyEnd to, string target, string mode = "Create")
        {
            var copyId = Guid.NewGuid().ToString();
            await Client.PostAsJsonAsync("/api/tableCopy", new Dictionary<string, object?>(Body(from, table, to, target, mode)) { ["copyId"] = copyId }).ShouldBeAsync(HttpStatusCode.Accepted);
            return copyId;
        }

        internal Task<JsonElement> FinishAsync(string copyId) => Hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);

        internal async Task<JsonElement> CopyAsync(CopyEnd from, string table, CopyEnd to, string target, string mode = "Create")
        {
            var finished = await FinishAsync(await StartCopyAsync(from, table, to, target, mode));
            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
            return finished;
        }

        // The message of a copy that failed.
        internal async Task<string> FailAsync(CopyEnd from, string table, CopyEnd to, string target, string mode = "Create")
        {
            var finished = await FinishAsync(await StartCopyAsync(from, table, to, target, mode));
            Assert.Equal("Failed", Text(finished, "status"));
            return Text(finished, "error")!;
        }

        // Once some rows are over, it is stopped.
        internal async Task<JsonElement> StopAsync(string copyId)
        {
            Assert.NotNull(await Hub.WaitForCopyProgressAsync(copyId, progress => progress.GetProperty("rowsCopied").GetInt64() > 0, CopyTimeout));
            await Client.PostAsync($"/api/tableCopy/cancel/{copyId}", null).ShouldBeAsync(HttpStatusCode.NoContent);
            return await Hub.WaitForCopyFinishedAsync(copyId, TimeSpan.FromSeconds(15));
        }

        internal static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

        internal static JsonElement Column(JsonElement review, string name) => review.GetProperty("columns").EnumerateArray().Single(column => Text(column, "name") == name);

        // "Loss: The sentence."
        internal static string[] Remarks(JsonElement element) => [.. element.GetProperty("remarks").EnumerateArray().Select(remark => $"{Text(remark, "weight")}: {Text(remark, "text")}")];
    }
}

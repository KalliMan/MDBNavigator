using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class SqliteCollection : ICollectionFixture<SqliteAppFixture>
    {
        public const string Name = "API with a folder for SQLite files";
    }

    // An app with a temporary folder as Sqlite:Folder. No container: that is why it isn't an AppFixture. The connection guard is in
    // Public mode, the strictest: a SQLite connection has no host for it to refuse.
    public sealed class SqliteAppFixture : IAsyncLifetime
    {
        public const string Database = "shop.db";

        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mdbnav-tests-sqlite-");

        public ApiFactory Factory { get; private set; } = null!;
        public string Folder => _folder.FullName;

        public Task InitializeAsync()
        {
            CreateDatabase(Path.Combine(Folder, Database), """
                create table customer (id integer primary key, email varchar(200) not null unique, note);
                create table "order line" (order_id int, line int, customer_id int constraint fk_customer references customer(id), price numeric(10,2) check (price > 0),
                    constraint pk_line primary key (order_id, line));
                create index ix_price on "order line"(price);
                create view customer_view as select id, email from customer;
                insert into customer values (1, 'a@example.test', null);
                """);
            CreateDatabase(Path.Combine(Folder, "second.sqlite"), "create table other (x);");
            File.WriteAllText(Path.Combine(Folder, "text.db"), new string('a', 5000));
            File.WriteAllBytes(Path.Combine(Folder, "empty.db"), []);

            Factory = new ApiFactory(new Dictionary<string, string> { ["Sqlite:Folder"] = Folder, ["ConnectionGuard:Mode"] = "Public" });
            _ = Factory.Server;
            return Task.CompletedTask;
        }

        public async Task DisposeAsync()
        {
            await Factory.DisposeAsync();
            // The pool still holds the app's own file open.
            SqliteConnection.ClearAllPools();
            File.Delete(Factory.AppDbPath);
            _folder.Delete(recursive: true);
        }

        // A client of a new account, with its cookie and tab id.
        public Task<HttpClient> NewUserAsync() => NewUserAsync(Factory);

        // Also for a test with an app of its own.
        public static async Task<HttpClient> NewUserAsync(ApiFactory factory)
        {
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
            var user = new { email = $"user-{Guid.NewGuid():N}@example.test", password = AppFixture.UserPassword };
            await client.PostAsJsonAsync("/api/auth/register", user).ShouldBeAsync(HttpStatusCode.OK);
            var signedIn = await client.PostAsJsonAsync("/api/auth/login?useCookies=true", user).ShouldBeAsync(HttpStatusCode.OK);
            client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", signedIn.Headers.GetValues("Set-Cookie").Select(value => value.Split(';')[0])));
            client.DefaultRequestHeaders.Add("id", Guid.NewGuid().ToString());
            return client;
        }

        public static object ConnectBody(string? databaseName = null, string serverName = "", int port = 0, string userName = "", string password = "", string? encryption = null)
            => new { serverType = "SQLite", serverName, port, userName, password, databaseName, encryption };

        public static async Task<string> ConnectAsync(HttpClient client)
        {
            var response = await client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody()).ShouldBeAsync(HttpStatusCode.OK);
            return (await response.JsonAsync()).GetProperty("connectionId").GetString()!;
        }

        // Listens for the client's tab.
        public static Task<HubListener> ListenAsync(ApiFactory factory, HttpClient client)
            => HubListener.StartAsync(factory, client.DefaultRequestHeaders.GetValues("id").Single(), client.DefaultRequestHeaders.GetValues("Cookie").Single());

        // Starts a script and answers with its execution id. plan: "Estimate" or "Analyze" asks for the statement's plan.
        public static async Task<string> StartAsync(HttpClient client, string connectionId, string sql, string database = Database, string plan = "None")
        {
            var executionId = Guid.NewGuid().ToString();
            await client.PostAsJsonAsync("/api/databaseCommand", new { connectionId, databaseName = database, cmdQuery = sql, executionId, plan })
                .ShouldBeAsync(HttpStatusCode.Accepted);
            return executionId;
        }

        public static async Task<QueryRun> FinishAsync(HubListener hub, string executionId)
        {
            var finished = await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30));
            return new QueryRun(executionId, hub.Statements(executionId), hub.Batches(executionId), finished,
                hub.StatementResults(executionId), hub.Notices(executionId), hub.Arrival(executionId));
        }

        // One script of a new user, from start to end.
        public static async Task<QueryRun> RunAsync(ApiFactory factory, string sql, string database = Database, string plan = "None")
        {
            using var client = await NewUserAsync(factory);
            var connectionId = await ConnectAsync(client);
            await using var hub = await ListenAsync(factory, client);
            return await FinishAsync(hub, await StartAsync(client, connectionId, sql, database, plan));
        }

        public static void CreateDatabase(string path, string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString);
            connection.Open();
            Run(connection, sql);
        }

        // Goes through every result and row: ExecuteNonQuery would swallow the error of a later statement, and a setup that half
        // ran would go unnoticed.
        public static void Run(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            do
            {
                while (reader.Read())
                {
                }
            }
            while (reader.NextResult());
        }
    }
}

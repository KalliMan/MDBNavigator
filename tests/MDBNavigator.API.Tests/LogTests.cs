using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // PostgreSQL's errors name values ("invalid input syntax for type integer: ..."): the user gets them, the log doesn't.
    [Collection(ApiCollection.Name)]
    public class LogTests
    {
        private readonly AppFixture _fixture;

        public LogTests(AppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_rows_value_is_never_logged()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var _s = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();
            var table = $"log_{Guid.NewGuid():N}";
            var value = $"secret-{Guid.NewGuid():N}";
            // In two parts, as the text of a query could be logged some day.
            await session.RunAsync(connectionId, $"create table {table} (v text); insert into {table} values ('{value[..20]}' || '{value[20..]}'); create table {table}_n (v int);", hub);

            var run = await session.RunAsync(connectionId, $"select v::int from {table}", hub);
            Assert.Contains(value, run.Finished.GetProperty("error").GetString());
            Assert.Contains("PostgresException 22P02", Assert.Single(_fixture.Factory.Log.With(run.ExecutionId)));

            var copyId = Guid.NewGuid().ToString();
            await session.Client.PostAsJsonAsync("/api/tableCopy", new
            {
                copyId, sourceConnectionId = connectionId, sourceDatabase = AppFixture.Database, sourceSchema = "public", sourceTable = table,
                targetConnectionId = connectionId, targetDatabase = AppFixture.Database, targetSchema = "public", targetTable = $"{table}_n", mode = "Append"
            }).ShouldBeAsync(HttpStatusCode.Accepted);
            Assert.Contains(value, (await hub.WaitForCopyFinishedAsync(copyId, TimeSpan.FromSeconds(30))).GetProperty("error").GetString());
            Assert.Contains("PostgresException 22P02", Assert.Single(_fixture.Factory.Log.With(copyId)));

            // Through the error middleware.
            var rows = await session.Client.PostAsJsonAsync($"/api/tableData/rows/{connectionId}", new { database = AppFixture.Database, schema = "public", table, filter = "v::int = 1" });
            Assert.Contains(value, await rows.ErrorMessageAsync());
            Assert.Contains("PostgresException 22P02", Assert.Single(_fixture.Factory.Log.With($"/api/tableData/rows/{connectionId} failed")));

            Assert.Empty(_fixture.Factory.Log.With(value));
        }
    }
}

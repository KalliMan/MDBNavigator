using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // SQL Server's errors name values ("The duplicate key value is (...)"): the user gets them, the log doesn't.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerLogTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerLogTests(SqlServerAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_rows_value_is_never_logged()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var _s = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            await SqlServerAppFixture.EnsureListeningAsync(session, connectionId, hub);
            var table = $"log_{Guid.NewGuid():N}";
            var value = $"secret-{Guid.NewGuid():N}";
            var log = _fixture.App.Factory.Log;
            // In two parts, as the text of a query could be logged some day.
            await SqlServerAppFixture.RunAsync(session, connectionId, $"CREATE TABLE dbo.{table} (v varchar(50)); INSERT dbo.{table} VALUES (CONCAT('{value[..20]}', '{value[20..]}')); CREATE TABLE dbo.{table}_u (v varchar(50) PRIMARY KEY); INSERT dbo.{table}_u SELECT v FROM dbo.{table};", hub);

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, $"INSERT dbo.{table}_u SELECT v FROM dbo.{table}", hub);
            Assert.Contains(value, run.Finished.GetProperty("error").GetString());
            Assert.Contains("SqlServerBatchException 2627", Assert.Single(log.With(run.ExecutionId)));

            var copyId = Guid.NewGuid().ToString();
            await session.Client.PostAsJsonAsync("/api/tableCopy", new
            {
                copyId, sourceConnectionId = connectionId, sourceDatabase = SqlServerAppFixture.Database, sourceSchema = "dbo", sourceTable = table,
                targetConnectionId = connectionId, targetDatabase = SqlServerAppFixture.Database, targetSchema = "dbo", targetTable = $"{table}_u", mode = "Append"
            }).ShouldBeAsync(HttpStatusCode.Accepted);
            Assert.Contains(value, (await hub.WaitForCopyFinishedAsync(copyId, TimeSpan.FromSeconds(30))).GetProperty("error").GetString());
            Assert.Contains("SqlException 2627", Assert.Single(log.With(copyId)));

            // Through the error middleware.
            var rows = await session.Client.PostAsJsonAsync($"/api/tableData/rows/{connectionId}", new { database = SqlServerAppFixture.Database, schema = "dbo", table, filter = "CONVERT(int, v) = 1" });
            Assert.Contains(value, await rows.ErrorMessageAsync());
            Assert.Contains("SqlException 245", Assert.Single(log.With($"/api/tableData/rows/{connectionId} failed")));

            Assert.Empty(log.With(value));
        }
    }
}

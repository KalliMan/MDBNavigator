using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.SqlServer;
using System.Data.Common;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // Parts of SqlServerQueryRunner the hub can't show: the command timeout (a setting the API's fixtures don't vary) and
    // a consumer that leaves the stream half way. They use the provider directly against the fixture's SQL Server, so no
    // other fixture or container is needed.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerRunnerTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerRunnerTests(SqlServerAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_command_timeout_fails_the_batch_and_loses_what_was_still_buffered()
        {
            await using var client = await ConnectAsync();

            var items = new List<QueryStreamItem>();
            var error = await Assert.ThrowsAnyAsync<DbException>(async () =>
            {
                await foreach (var item in client.Queries.StreamQuery("select 1 as a; waitfor delay '00:00:06'; select 2 as b", 100, commandTimeoutSeconds: 2))
                {
                    items.Add(item);
                }
            });

            // SqlClient reports its own timeout as error -2; the result set before the wait was still in the server's buffer
            // and is lost with it (checked), so nothing but the start of the batch arrived.
            Assert.StartsWith("Msg -2, Level 11, State 0:", error.Message);
            Assert.Single(items);
            Assert.IsType<StatementStarted>(items[0]);
        }

        [Fact]
        public async Task A_command_timeout_of_zero_means_no_limit()
        {
            await using var client = await ConnectAsync();

            var items = new List<QueryStreamItem>();
            await foreach (var item in client.Queries.StreamQuery("waitfor delay '00:00:03'; select 1 as a", 100, commandTimeoutSeconds: 0))
            {
                items.Add(item);
            }

            Assert.Equal(1, Assert.Single(items.OfType<StatementFinished>()).RowCount);
        }

        // A consumer that stops reading (QueryExecution does when the run is stopped or a limit is hit) disposes the
        // enumerator; the runner's finally must then roll back the transaction the first batch left open.
        [Fact]
        public async Task A_transaction_is_rolled_back_when_the_consumer_leaves_the_stream()
        {
            var table = $"smoke_leave_{Guid.NewGuid():N}";
            await using (var client = await ConnectAsync())
            {
                var script = $"begin transaction; create table dbo.{table} (id int)\nGO\n"
                    + "select a.object_id from sys.all_objects a cross join sys.all_objects b cross join sys.all_objects c";
                await using var items = client.Queries.StreamQuery(script, 10).GetAsyncEnumerator();
                while (await items.MoveNextAsync() && items.Current is not QueryBatch)
                {
                }
                Assert.IsType<QueryBatch>(items.Current);
            }

            // Another database, so another connection pool: a pooled connection that kept the transaction would not be reused.
            await using var other = await ConnectAsync("master");
            var rows = new List<object?[]>();
            await foreach (var item in other.Queries.StreamQuery($"set lock_timeout 2000; select count(*) from smoke.sys.tables where name = '{table}'", 10))
            {
                if (item is QueryBatch batch)
                {
                    rows.AddRange(batch.Rows);
                }
            }

            Assert.Equal(0, Assert.Single(rows)[0]);
        }

        private async Task<IDatabaseClient> ConnectAsync(string database = SqlServerAppFixture.Database)
        {
            var settings = new ConnectionSettings
            {
                ServerType = ServerType.MSSQLServer,
                ServerName = _fixture.Host,
                Port = _fixture.Port,
                UserName = SqlServerAppFixture.SaUser,
                Password = SqlServerAppFixture.SaPassword,
                DatabaseName = database
            };
            var addresses = await Dns.GetHostAddressesAsync(_fixture.Host);
            return await new SqlServerProvider().ConnectAsync(settings, addresses.OrderBy(address => address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork).Take(1).ToList(), database);
        }
    }
}

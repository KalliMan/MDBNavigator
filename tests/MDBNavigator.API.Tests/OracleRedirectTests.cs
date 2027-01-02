using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests
{
    // An Oracle server can send the driver on to another address, past the guard. So in Public mode the app doesn't even contact it
    // (docs/specs/oracle.md, "Testing"). The listener stands for the hostile server; it needs no Oracle.
    [Collection(PublicGuardCollection.Name)]
    public class OracleRedirectTests
    {
        private readonly PublicGuardAppFixture _fixture;

        public OracleRedirectTests(PublicGuardAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_server_that_could_redirect_is_never_contacted()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", new
                {
                    serverType = "Oracle",
                    serverName = "127.0.0.1",
                    port = ((IPEndPoint)listener.LocalEndpoint).Port,
                    userName = "scott",
                    password = "Not-used-1",
                    databaseName = "FREEPDB1"
                }).ShouldBeAsync(HttpStatusCode.BadRequest);

                // Refused for being Oracle, not only for being a local address, as every server type would be here.
                Assert.Contains("Oracle connections aren't allowed on this server", await response.ErrorMessageAsync());
                // A connection that was made would be waiting here to be accepted.
                Assert.False(listener.Pending());
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}

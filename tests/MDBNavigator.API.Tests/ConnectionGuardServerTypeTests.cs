using MDBNavigator.Connections.Contracts;
using MDBNavigator.Connections.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The guard's rule for MS SQL Server (spec decision 8a): refused in Public mode, allowed in AllowList and Off.
    public class ConnectionGuardServerTypeTests
    {
        private const string SqlServerRefused = "MS SQL Server connections aren't allowed on this server: "
            + "SQL Server can send a connection on to another address, which this server's address check can't follow.";

        private static ConnectionGuard Guard(ConnectionGuardMode mode, params string[] allow)
            => new(new ConnectionGuardOptions { Mode = mode, Allow = [.. allow] }, NullLogger<ConnectionGuard>.Instance);

        [Fact]
        public async Task Public_refuses_SQL_Server()
        {
            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => Guard(ConnectionGuardMode.Public).GetAllowedAddressesAsync("1.1.1.1", ServerType.MSSQLServer));

            Assert.Equal(SqlServerRefused, ex.Message);
        }

        [Fact]
        public async Task Public_refuses_SQL_Server_before_looking_the_host_up()
        {
            // ".invalid" never resolves (RFC 6761): a lookup would throw a SocketException instead.
            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => Guard(ConnectionGuardMode.Public).GetAllowedAddressesAsync("sqlserver.invalid", ServerType.MSSQLServer));

            Assert.Equal(SqlServerRefused, ex.Message);
        }

        [Fact]
        public async Task Public_still_allows_PostgreSQL()
        {
            var addresses = await Guard(ConnectionGuardMode.Public).GetAllowedAddressesAsync("1.1.1.1", ServerType.PostgreSQL);

            Assert.Equal([IPAddress.Parse("1.1.1.1")], addresses);
        }

        [Fact]
        public async Task Public_refuses_an_allow_listed_SQL_Server()
        {
            var guard = Guard(ConnectionGuardMode.Public, "10.1.2.3");

            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => guard.GetAllowedAddressesAsync("10.1.2.3", ServerType.MSSQLServer));
            Assert.Equal(SqlServerRefused, ex.Message);

            // The same host works for PostgreSQL, so the entry itself is fine.
            Assert.Equal([IPAddress.Parse("10.1.2.3")], await guard.GetAllowedAddressesAsync("10.1.2.3", ServerType.PostgreSQL));
        }

        [Fact]
        public async Task AllowList_allows_a_listed_SQL_Server()
        {
            var addresses = await Guard(ConnectionGuardMode.AllowList, "10.1.2.3").GetAllowedAddressesAsync("10.1.2.3", ServerType.MSSQLServer);

            Assert.Equal([IPAddress.Parse("10.1.2.3")], addresses);
        }

        [Fact]
        public async Task AllowList_still_refuses_an_unlisted_SQL_Server()
        {
            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => Guard(ConnectionGuardMode.AllowList, "10.1.2.3").GetAllowedAddressesAsync("10.1.2.4", ServerType.MSSQLServer));

            Assert.Equal("This server only connects to the database servers its administrator has listed (10.1.2.4 isn't one of them).", ex.Message);
        }

        [Fact]
        public async Task Off_allows_SQL_Server_anywhere()
        {
            var addresses = await Guard(ConnectionGuardMode.Off).GetAllowedAddressesAsync("127.0.0.1", ServerType.MSSQLServer);

            Assert.Equal([IPAddress.Parse("127.0.0.1")], addresses);
        }
    }
}

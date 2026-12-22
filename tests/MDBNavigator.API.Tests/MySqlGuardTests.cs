using MDBNavigator.Connections.Contracts;
using MDBNavigator.Connections.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The guard's rule for MySQL and MariaDB: unlike MS SQL Server they are allowed in Public mode, because their driver has a
    // switch against being sent on to another address, which MySqlClient keeps off. No container needed.
    public class MySqlGuardTests
    {
        private static ConnectionGuard Guard(ConnectionGuardMode mode)
            => new(new ConnectionGuardOptions { Mode = mode, Allow = [] }, NullLogger<ConnectionGuard>.Instance);

        [Fact]
        public async Task Public_allows_a_public_address_for_MySQL()
        {
            var addresses = await Guard(ConnectionGuardMode.Public).GetAllowedAddressesAsync("1.1.1.1", ServerType.MySQL);

            Assert.Equal([IPAddress.Parse("1.1.1.1")], addresses);
        }

        [Fact]
        public async Task Public_still_refuses_a_local_address_for_MySQL()
        {
            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => Guard(ConnectionGuardMode.Public).GetAllowedAddressesAsync("127.0.0.1", ServerType.MySQL));

            Assert.Equal("Connections to private or local network addresses aren't allowed on this server (127.0.0.1).", ex.Message);
        }
    }
}

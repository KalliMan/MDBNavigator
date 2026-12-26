using MDBNavigator.Connections.Contracts;
using MDBNavigator.Connections.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The guard's rule for MongoDB: allowed in Public mode, because the provider keeps the driver to the one address
    // (MongoDirectConnectionTests). No container needed.
    public class MongoGuardTests
    {
        private static ConnectionGuard Guard(ConnectionGuardMode mode)
            => new(new ConnectionGuardOptions { Mode = mode, Allow = [] }, NullLogger<ConnectionGuard>.Instance);

        [Fact]
        public async Task Public_allows_a_public_address_for_MongoDB()
        {
            var addresses = await Guard(ConnectionGuardMode.Public).GetAllowedAddressesAsync("1.1.1.1", ServerType.MongoDB);

            Assert.Equal([IPAddress.Parse("1.1.1.1")], addresses);
        }

        [Fact]
        public async Task Public_still_refuses_a_local_address_for_MongoDB()
        {
            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => Guard(ConnectionGuardMode.Public).GetAllowedAddressesAsync("127.0.0.1", ServerType.MongoDB));

            Assert.Equal("Connections to private or local network addresses aren't allowed on this server (127.0.0.1).", ex.Message);
        }
    }
}

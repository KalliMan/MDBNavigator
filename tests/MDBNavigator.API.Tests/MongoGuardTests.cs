using MDBNavigator.Connections.Contracts;
using MDBNavigator.Connections.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The guard's rule for MongoDB (docs/specs/mongodb.md, decision 9): refused in Public mode, because a hostile server's answers can end the
    // app; allowed in AllowList and Off. As for MS SQL Server (ConnectionGuardServerTypeTests). No container needed.
    public class MongoGuardTests
    {
        internal const string Refused = "MongoDB connections aren't allowed on this server: "
            + "a hostile MongoDB server could bring this app down, because its answers can't be checked before the app reads them.";

        private static ConnectionGuard Guard(ConnectionGuardMode mode, params string[] allow)
            => new(new ConnectionGuardOptions { Mode = mode, Allow = [.. allow] }, NullLogger<ConnectionGuard>.Instance);

        [Fact]
        public async Task Public_refuses_MongoDB()
        {
            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => Guard(ConnectionGuardMode.Public).GetAllowedAddressesAsync("1.1.1.1", ServerType.MongoDB));

            Assert.Equal(Refused, ex.Message);
        }

        [Fact]
        public async Task Public_refuses_MongoDB_before_looking_the_host_up()
        {
            // ".invalid" never resolves (RFC 6761): a lookup would throw a SocketException instead.
            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => Guard(ConnectionGuardMode.Public).GetAllowedAddressesAsync("mongo.invalid", ServerType.MongoDB));

            Assert.Equal(Refused, ex.Message);
        }

        [Theory]
        [InlineData("10.1.2.3", "10.1.2.3")]
        [InlineData("10.1.0.0/16", "10.1.2.3")]
        [InlineData("mongo.invalid", "mongo.invalid")]
        public async Task Public_refuses_an_allow_listed_MongoDB(string allow, string host)
        {
            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => Guard(ConnectionGuardMode.Public, allow).GetAllowedAddressesAsync(host, ServerType.MongoDB));

            Assert.Equal(Refused, ex.Message);
        }

        [Fact]
        public async Task AllowList_allows_a_listed_MongoDB()
        {
            var addresses = await Guard(ConnectionGuardMode.AllowList, "10.1.2.3").GetAllowedAddressesAsync("10.1.2.3", ServerType.MongoDB);

            Assert.Equal([IPAddress.Parse("10.1.2.3")], addresses);
        }

        [Fact]
        public async Task AllowList_still_refuses_an_unlisted_MongoDB()
        {
            var ex = await Assert.ThrowsAsync<ConnectionNotAllowedException>(
                () => Guard(ConnectionGuardMode.AllowList, "10.1.2.3").GetAllowedAddressesAsync("10.1.2.4", ServerType.MongoDB));

            Assert.Equal("This server only connects to the database servers its administrator has listed (10.1.2.4 isn't one of them).", ex.Message);
        }

        [Fact]
        public async Task Off_allows_MongoDB_anywhere()
        {
            var addresses = await Guard(ConnectionGuardMode.Off).GetAllowedAddressesAsync("127.0.0.1", ServerType.MongoDB);

            Assert.Equal([IPAddress.Parse("127.0.0.1")], addresses);
        }
    }
}

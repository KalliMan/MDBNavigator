using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // What the shared types say about a server type without a network.
    public class SqliteEncryptionTests
    {
        [Fact]
        public void Only_SQLite_uses_no_network()
        {
            Assert.All(Enum.GetValues<ServerType>(), type => Assert.Equal(type != ServerType.SQLite, ServerTypes.UsesNetwork(type)));
        }

        [Fact]
        public void The_only_encryption_of_SQLite_is_none()
        {
            Assert.Equal(EncryptionMode.None, ConnectionEncryption.DefaultFor(ServerType.SQLite).Mode);

            foreach (var mode in Enum.GetValues<EncryptionMode>())
            {
                var problem = ConnectionEncryption.Create(mode, true, null).ProblemFor(ServerType.SQLite);

                Assert.Equal(mode == EncryptionMode.None ? null : "A SQLite connection has no encryption.", problem);
            }
        }

        [Fact]
        public void The_name_of_SQLite_is_known_both_ways()
        {
            Assert.True(ServerTypes.TryParse("SQLite", out var type));
            Assert.Equal(ServerType.SQLite, type);
            Assert.Equal("SQLite", ServerTypes.NameOf(ServerType.SQLite));
        }
    }
}

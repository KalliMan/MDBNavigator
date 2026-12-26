using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    public class MongoProviderTests
    {
        [Fact]
        public void The_server_type_has_its_API_name()
        {
            Assert.True(ServerTypes.TryParse("MongoDB", out var parsed));
            Assert.Equal(ServerType.MongoDB, parsed);
            Assert.Equal("MongoDB", ServerTypes.NameOf(ServerType.MongoDB));
            Assert.True(ServerTypes.UsesNetwork(ServerType.MongoDB));
        }

        [Theory]
        [InlineData(ServerType.PostgreSQL)]
        [InlineData(ServerType.MSSQLServer)]
        [InlineData(ServerType.MySQL)]
        [InlineData(ServerType.SQLite)]
        [InlineData(ServerType.None)]
        public void Only_MongoDB_goes_without_a_user(ServerType other)
        {
            Assert.True(ServerTypes.SignInIsOptional(ServerType.MongoDB));
            Assert.False(ServerTypes.SignInIsOptional(other));
        }

        [Fact]
        public void The_encryption_choices_are_PostgreSQLs()
        {
            Assert.Equal(ConnectionEncryption.DefaultFor(ServerType.PostgreSQL), ConnectionEncryption.DefaultFor(ServerType.MongoDB));
            Assert.Null(ConnectionEncryption.Create(EncryptionMode.VerifyFull, false, null).ProblemFor(ServerType.MongoDB));
            Assert.Equal("Encryption must be prefer, require or verify-full.",
                ConnectionEncryption.Create(EncryptionMode.Mandatory, true, null).ProblemFor(ServerType.MongoDB));
        }

        // Each step that builds one changes this.
        [Fact]
        public void The_features_are_those_that_are_built() => Assert.Equal([DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant], new MongoProvider().Features.Order());
    }
}

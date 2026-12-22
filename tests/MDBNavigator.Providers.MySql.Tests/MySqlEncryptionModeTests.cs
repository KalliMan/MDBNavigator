using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.MySql.Tests
{
    // What the shared encryption rules say about MySQL and MariaDB.
    public class MySqlEncryptionModeTests
    {
        [Fact]
        public void The_default_is_prefer_and_trusting()
        {
            var encryption = ConnectionEncryption.DefaultFor(ServerType.MySQL);

            Assert.Equal(EncryptionMode.Prefer, encryption.Mode);
            Assert.True(encryption.TrustServerCertificate);
        }

        [Theory]
        [InlineData(EncryptionMode.Prefer, true)]
        [InlineData(EncryptionMode.Require, true)]
        [InlineData(EncryptionMode.VerifyFull, false)]
        public void The_three_modes_fit_MySQL(EncryptionMode mode, bool trust)
            => Assert.Null(ConnectionEncryption.Create(mode, trust, null).ProblemFor(ServerType.MySQL));

        [Theory]
        [InlineData(EncryptionMode.Mandatory)]
        [InlineData(EncryptionMode.Strict)]
        [InlineData(EncryptionMode.None)]
        public void The_other_modes_are_refused_with_the_PostgreSQL_message(EncryptionMode mode)
            => Assert.Equal("Encryption must be prefer, require or verify-full.", ConnectionEncryption.Create(mode, true, null).ProblemFor(ServerType.MySQL));

        [Fact]
        public void SQL_Server_still_takes_only_its_own_modes()
        {
            Assert.Equal("Encryption must be mandatory or strict.", ConnectionEncryption.Create(EncryptionMode.Prefer, true, null).ProblemFor(ServerType.MSSQLServer));
            Assert.Null(ConnectionEncryption.Create(EncryptionMode.Strict, false, null).ProblemFor(ServerType.MSSQLServer));
        }

        [Fact]
        public void The_server_type_name_maps_both_ways()
        {
            Assert.True(ServerTypes.TryParse("MySQL", out var parsed));
            Assert.Equal(ServerType.MySQL, parsed);
            Assert.Equal("MySQL", ServerTypes.NameOf(ServerType.MySQL));
        }
    }
}

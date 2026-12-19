using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    // The rules of ConnectionEncryption, which every provider and the connections module share. They sit here because this
    // is the provider test project that runs without Docker next to the code that uses them first.
    public class ConnectionEncryptionTests
    {
        [Fact]
        public void The_defaults_are_encrypted_and_not_checked_as_before()
        {
            var postgres = ConnectionEncryption.DefaultFor(ServerType.PostgreSQL);
            var sqlServer = ConnectionEncryption.DefaultFor(ServerType.MSSQLServer);

            Assert.Equal(EncryptionMode.Prefer, postgres.Mode);
            Assert.Equal(EncryptionMode.Mandatory, sqlServer.Mode);
            Assert.All(new[] { postgres, sqlServer }, e =>
            {
                Assert.True(e.TrustServerCertificate);
                Assert.False(e.ChecksCertificate);
                Assert.Null(e.HostNameInCertificate);
            });
        }

        [Fact]
        public void Settings_without_a_choice_get_the_default_of_their_server_type()
        {
            var settings = new ConnectionSettings { ServerType = ServerType.MSSQLServer, ServerName = "h", UserName = "u", Password = "p" };

            Assert.Null(settings.Encryption);
            Assert.Equal(ConnectionEncryption.DefaultFor(ServerType.MSSQLServer), settings.EffectiveEncryption);
        }

        [Theory]
        // Prefer, Require: always trusting, no name, whatever was given.
        [InlineData(EncryptionMode.Prefer, false, "db", true, null)]
        [InlineData(EncryptionMode.Require, false, "db", true, null)]
        [InlineData(EncryptionMode.None, false, "db", true, null)]
        // VerifyFull: always checking, no name.
        [InlineData(EncryptionMode.VerifyFull, true, "db", false, null)]
        [InlineData(EncryptionMode.VerifyFull, false, null, false, null)]
        // Mandatory: trust as given, the name only when checking, trimmed, blank is none.
        [InlineData(EncryptionMode.Mandatory, true, "db", true, null)]
        [InlineData(EncryptionMode.Mandatory, false, "  db.example.com ", false, "db.example.com")]
        [InlineData(EncryptionMode.Mandatory, false, "   ", false, null)]
        [InlineData(EncryptionMode.Mandatory, false, null, false, null)]
        // Strict: always checking, the name trimmed.
        [InlineData(EncryptionMode.Strict, true, " db ", false, "db")]
        [InlineData(EncryptionMode.Strict, false, "", false, null)]
        public void Create_derives_what_the_mode_decides(EncryptionMode mode, bool trust, string? name, bool expectedTrust, string? expectedName)
        {
            var encryption = ConnectionEncryption.Create(mode, trust, name);

            Assert.Equal(mode, encryption.Mode);
            Assert.Equal(expectedTrust, encryption.TrustServerCertificate);
            Assert.Equal(!expectedTrust, encryption.ChecksCertificate);
            Assert.Equal(expectedName, encryption.HostNameInCertificate);
        }

        [Theory]
        [InlineData(ServerType.PostgreSQL, EncryptionMode.Prefer, true)]
        [InlineData(ServerType.PostgreSQL, EncryptionMode.Require, true)]
        [InlineData(ServerType.PostgreSQL, EncryptionMode.VerifyFull, true)]
        [InlineData(ServerType.PostgreSQL, EncryptionMode.Mandatory, false)]
        [InlineData(ServerType.PostgreSQL, EncryptionMode.Strict, false)]
        [InlineData(ServerType.PostgreSQL, EncryptionMode.None, false)]
        [InlineData(ServerType.MSSQLServer, EncryptionMode.Mandatory, true)]
        [InlineData(ServerType.MSSQLServer, EncryptionMode.Strict, true)]
        [InlineData(ServerType.MSSQLServer, EncryptionMode.Prefer, false)]
        [InlineData(ServerType.MSSQLServer, EncryptionMode.Require, false)]
        [InlineData(ServerType.MSSQLServer, EncryptionMode.VerifyFull, false)]
        [InlineData(ServerType.MSSQLServer, EncryptionMode.None, false)]
        public void A_mode_fits_only_its_own_server_type(ServerType serverType, EncryptionMode mode, bool fits)
        {
            var problem = ConnectionEncryption.Create(mode, true, null).ProblemFor(serverType);

            Assert.Equal(fits, problem is null);
            if (!fits)
            {
                Assert.Equal(serverType == ServerType.PostgreSQL ? "Encryption must be prefer, require or verify-full." : "Encryption must be mandatory or strict.", problem);
            }
        }

        [Fact]
        public void Nothing_is_said_about_a_missing_server_type()
        {
            // The server type has its own message.
            Assert.Null(ConnectionEncryption.Create(EncryptionMode.None, true, null).ProblemFor(ServerType.None));
            Assert.Null(ConnectionEncryption.Create(EncryptionMode.Strict, false, "a b").ProblemFor(ServerType.None));
        }

        [Theory]
        [InlineData("db.example.com", true)]
        [InlineData("DB_1.example-test", true)]
        [InlineData("db example", false)]
        [InlineData("db.example.com/", false)]
        [InlineData("dö.example.com", false)]
        [InlineData("db:5432", false)]
        public void The_certificate_name_has_only_host_name_characters(string name, bool fits)
        {
            var problem = ConnectionEncryption.Create(EncryptionMode.Strict, false, name).ProblemFor(ServerType.MSSQLServer);

            Assert.Equal(fits, problem is null);
            if (!fits)
            {
                Assert.Equal("The certificate name may contain only letters, digits, '.', '-' and '_' (at most 253 characters).", problem);
            }
        }

        [Fact]
        public void The_certificate_name_may_have_253_characters_and_not_more()
        {
            Assert.Null(ConnectionEncryption.Create(EncryptionMode.Strict, false, new string('a', 253)).ProblemFor(ServerType.MSSQLServer));
            Assert.NotNull(ConnectionEncryption.Create(EncryptionMode.Strict, false, new string('a', 254)).ProblemFor(ServerType.MSSQLServer));
        }

        [Fact]
        public void A_name_that_is_not_used_is_not_checked()
        {
            // Trusting drops the name, so a broken one can't matter.
            Assert.Null(ConnectionEncryption.Create(EncryptionMode.Mandatory, true, "not a name").ProblemFor(ServerType.MSSQLServer));
            Assert.Null(ConnectionEncryption.Create(EncryptionMode.VerifyFull, false, "not a name").ProblemFor(ServerType.PostgreSQL));
        }

        [Theory]
        [InlineData("prefer", EncryptionMode.Prefer)]
        [InlineData("require", EncryptionMode.Require)]
        [InlineData("verify-full", EncryptionMode.VerifyFull)]
        [InlineData("mandatory", EncryptionMode.Mandatory)]
        [InlineData("strict", EncryptionMode.Strict)]
        public void Names_parse_and_come_back(string name, EncryptionMode mode)
        {
            Assert.True(EncryptionModes.TryParse(name, out var parsed));
            Assert.Equal(mode, parsed);
            Assert.Equal(name, EncryptionModes.NameOf(mode));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Prefer")]
        [InlineData("verify_full")]
        [InlineData("verify-ca")]
        [InlineData("disable")]
        [InlineData("nonsense")]
        public void Any_other_name_is_none(string? name)
        {
            Assert.False(EncryptionModes.TryParse(name, out var mode));
            Assert.Equal(EncryptionMode.None, mode);
        }

        private static ConnectionEncryption Prefer => ConnectionEncryption.Create(EncryptionMode.Prefer, true, null);
        private static ConnectionEncryption Require => ConnectionEncryption.Create(EncryptionMode.Require, true, null);
        private static ConnectionEncryption VerifyFull => ConnectionEncryption.Create(EncryptionMode.VerifyFull, false, null);
        private static ConnectionEncryption MandatoryTrusting => ConnectionEncryption.Create(EncryptionMode.Mandatory, true, null);
        private static ConnectionEncryption MandatoryChecking(string? name = null) => ConnectionEncryption.Create(EncryptionMode.Mandatory, false, name);
        private static ConnectionEncryption Strict(string? name = null) => ConnectionEncryption.Create(EncryptionMode.Strict, false, name);

        public static TheoryData<ConnectionEncryption, ConnectionEncryption, bool> WeakerCases => new()
        {
            // PostgreSQL: Prefer < Require < VerifyFull.
            { Prefer, Prefer, false },
            { Prefer, Require, true },
            { Prefer, VerifyFull, true },
            { Require, Prefer, false },
            { Require, Require, false },
            { Require, VerifyFull, true },
            { VerifyFull, Prefer, false },
            { VerifyFull, Require, false },
            { VerifyFull, VerifyFull, false },
            // SQL Server: trusting < checking, Strict as strong as checking.
            { MandatoryTrusting, MandatoryTrusting, false },
            { MandatoryTrusting, MandatoryChecking(), true },
            { MandatoryTrusting, Strict(), true },
            { MandatoryChecking(), MandatoryTrusting, false },
            { MandatoryChecking(), MandatoryChecking(), false },
            { MandatoryChecking(), Strict(), false },
            { Strict(), MandatoryChecking(), false },
            { Strict(), MandatoryTrusting, false },
            // Another certificate name vouches for another server, in either direction, ignoring case.
            { MandatoryChecking("db.example.com"), MandatoryChecking(), true },
            { MandatoryChecking(), MandatoryChecking("db.example.com"), true },
            { MandatoryChecking("a.example.com"), Strict("b.example.com"), true },
            { MandatoryChecking("DB.example.com"), Strict("db.EXAMPLE.com"), false },
            { Strict("db.example.com"), Strict("db.example.com"), false },
        };

        [Theory]
        [MemberData(nameof(WeakerCases))]
        public void A_choice_is_weaker_by_check_encryption_or_certificate_name(ConnectionEncryption choice, ConnectionEncryption other, bool weaker)
        {
            Assert.Equal(weaker, choice.IsWeakerThan(other));
        }

        [Theory]
        [InlineData("db.example.com", "db.example.com")]
        [InlineData("  db.example.com  ", "db.example.com")]
        [InlineData("db.example.com.", "db.example.com")]
        [InlineData(" DB.Example.com. ", "DB.Example.com")]
        [InlineData("192.168.0.5", "192.168.0.5")]
        public void The_certificate_name_of_a_host_has_no_blanks_and_no_trailing_dot(string serverName, string expected)
        {
            Assert.Equal(expected, ConnectionEncryption.CertificateNameOf(serverName));
        }
    }
}

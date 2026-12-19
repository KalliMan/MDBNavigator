using MDBNavigator.Connections.Domain;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Domain.Tests
{
    // The encryption choice of a saved connection (2.9): its defaults, its rules, and the remembered password's rule that
    // a weaker choice forgets it.
    public class SavedConnectionEncryptionTests
    {
        private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime T1 = T0.AddHours(1);

        private static SavedConnectionDetails Postgres(ConnectionEncryption? encryption = null)
            => new("Prod", ServerType.PostgreSQL, "db.example.com", 5432, "app", "admin", null, encryption);

        private static SavedConnectionDetails SqlServer(ConnectionEncryption? encryption = null)
            => new("Prod", ServerType.MSSQLServer, "db.example.com", 1433, "app", "sa", null, encryption);

        private static ConnectionEncryption Prefer => ConnectionEncryption.Create(EncryptionMode.Prefer, true, null);
        private static ConnectionEncryption Require => ConnectionEncryption.Create(EncryptionMode.Require, true, null);
        private static ConnectionEncryption VerifyFull => ConnectionEncryption.Create(EncryptionMode.VerifyFull, false, null);
        private static ConnectionEncryption MandatoryTrusting => ConnectionEncryption.Create(EncryptionMode.Mandatory, true, null);
        private static ConnectionEncryption MandatoryChecking(string? name = null) => ConnectionEncryption.Create(EncryptionMode.Mandatory, false, name);
        private static ConnectionEncryption Strict(string? name = null) => ConnectionEncryption.Create(EncryptionMode.Strict, false, name);

        private static SavedConnection WithPassword(SavedConnectionDetails details)
        {
            var connection = SavedConnection.Create("local", details, T0);
            connection.RememberPassword([1, 2, 3], T0);
            return connection;
        }

        [Fact]
        public void Without_a_choice_each_server_type_gets_its_default()
        {
            var postgres = SavedConnection.Create("local", Postgres(), T0);
            var sqlServer = SavedConnection.Create("local", SqlServer(), T0);

            Assert.Equal(EncryptionMode.Prefer, postgres.EncryptionMode);
            Assert.Equal(EncryptionMode.Mandatory, sqlServer.EncryptionMode);
            Assert.All(new[] { postgres, sqlServer }, c =>
            {
                Assert.True(c.TrustServerCertificate);
                Assert.Null(c.HostNameInCertificate);
            });
        }

        [Fact]
        public void The_choice_is_kept_as_it_was_made_and_comes_back_as_a_value()
        {
            var connection = SavedConnection.Create("local", SqlServer(MandatoryChecking(" sql.example.com ")), T0);

            Assert.Equal(EncryptionMode.Mandatory, connection.EncryptionMode);
            Assert.False(connection.TrustServerCertificate);
            Assert.Equal("sql.example.com", connection.HostNameInCertificate);
            Assert.Equal(MandatoryChecking("sql.example.com"), connection.Encryption);
        }

        [Fact]
        public void A_mode_of_the_other_server_type_is_refused()
        {
            Assert.Throws<ArgumentException>(() => SavedConnection.Create("local", Postgres(Strict()), T0));
            Assert.Throws<ArgumentException>(() => SavedConnection.Create("local", Postgres(MandatoryTrusting), T0));
            Assert.Throws<ArgumentException>(() => SavedConnection.Create("local", SqlServer(VerifyFull), T0));
            Assert.Throws<ArgumentException>(() => SavedConnection.Create("local", SqlServer(Prefer), T0));
            Assert.Throws<ArgumentException>(() => SavedConnection.Create("local", Postgres(ConnectionEncryption.Create(EncryptionMode.None, true, null)), T0));
        }

        [Fact]
        public void A_bad_certificate_name_is_refused()
        {
            Assert.Throws<ArgumentException>(() => SavedConnection.Create("local", SqlServer(Strict("not a name")), T0));
        }

        [Fact]
        public void A_refused_update_leaves_the_choice_and_the_password_as_they_were()
        {
            var connection = WithPassword(Postgres(VerifyFull));

            Assert.Throws<ArgumentException>(() => connection.Update(Postgres(Strict()), T1));

            Assert.Equal(EncryptionMode.VerifyFull, connection.EncryptionMode);
            Assert.Equal(new byte[] { 1, 2, 3 }, connection.ProtectedPassword);
        }

        public static TheoryData<SavedConnectionDetails, SavedConnectionDetails, bool> PasswordRule => new()
        {
            // PostgreSQL: weaker forgets, equal and stronger keep.
            { Postgres(VerifyFull), Postgres(Require), true },
            { Postgres(VerifyFull), Postgres(), true },
            { Postgres(Require), Postgres(), true },
            { Postgres(Require), Postgres(VerifyFull), false },
            { Postgres(), Postgres(VerifyFull), false },
            { Postgres(VerifyFull), Postgres(VerifyFull), false },
            { Postgres(), Postgres(), false },
            // SQL Server.
            { SqlServer(MandatoryChecking()), SqlServer(MandatoryTrusting), true },
            { SqlServer(MandatoryChecking()), SqlServer(), true },
            { SqlServer(Strict()), SqlServer(MandatoryTrusting), true },
            { SqlServer(MandatoryTrusting), SqlServer(MandatoryChecking()), false },
            { SqlServer(MandatoryChecking()), SqlServer(Strict()), false },
            { SqlServer(Strict()), SqlServer(MandatoryChecking()), false },
            // Another certificate name vouches for another server.
            { SqlServer(MandatoryChecking("a.example.com")), SqlServer(MandatoryChecking("b.example.com")), true },
            { SqlServer(MandatoryChecking("a.example.com")), SqlServer(MandatoryChecking()), true },
            { SqlServer(MandatoryChecking()), SqlServer(MandatoryChecking("a.example.com")), true },
            { SqlServer(MandatoryChecking("a.example.com")), SqlServer(Strict("A.example.com")), false },
        };

        [Theory]
        [MemberData(nameof(PasswordRule))]
        public void Update_forgets_the_password_when_the_choice_gets_weaker_and_keeps_it_otherwise(
            SavedConnectionDetails before, SavedConnectionDetails after, bool forgotten)
        {
            var connection = WithPassword(before);

            connection.Update(after, T1);

            Assert.Equal(forgotten, connection.ProtectedPassword is null);
        }

        [Fact]
        public void An_entry_saved_before_the_choice_existed_counts_as_the_default()
        {
            // A row of the migration: Prefer (PostgreSQL) or Mandatory (SQL Server), trusting.
            var connection = WithPassword(SqlServer());

            connection.Update(SqlServer(MandatoryTrusting), T1);

            Assert.NotNull(connection.ProtectedPassword);
        }

        [Fact]
        public void MayUsePassword_needs_the_same_target_and_no_weaker_choice()
        {
            var connection = SavedConnection.Create("local", SqlServer(MandatoryChecking()), T0);

            Assert.True(connection.MayUsePassword(ServerType.MSSQLServer, " DB.example.com ", 1433, "sa", MandatoryChecking()));
            Assert.True(connection.MayUsePassword(ServerType.MSSQLServer, "db.example.com", 1433, "sa", Strict()));
            Assert.False(connection.MayUsePassword(ServerType.MSSQLServer, "db.example.com", 1433, "sa", MandatoryTrusting));
            Assert.False(connection.MayUsePassword(ServerType.MSSQLServer, "db.example.com", 1433, "sa", MandatoryChecking("other.example.com")));
            // The target alone still decides the rest.
            Assert.False(connection.MayUsePassword(ServerType.MSSQLServer, "other.example.com", 1433, "sa", MandatoryChecking()));
            Assert.False(connection.MayUsePassword(ServerType.MSSQLServer, "db.example.com", 1433, "SA", MandatoryChecking()));
        }

        [Fact]
        public void IsSameTarget_does_not_look_at_the_encryption()
        {
            var connection = SavedConnection.Create("local", SqlServer(Strict()), T0);

            Assert.True(connection.IsSameTarget(ServerType.MSSQLServer, "db.example.com", 1433, "sa"));
        }
    }
}

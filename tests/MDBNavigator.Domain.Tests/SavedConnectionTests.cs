using MDBNavigator.Connections.Domain;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Domain.Tests
{
    public class SavedConnectionTests
    {
        private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime T1 = T0.AddHours(1);
        private static readonly DateTime T2 = T0.AddHours(2);

        private static SavedConnectionDetails Details()
            => new("Prod", ServerType.PostgreSQL, "db.example.com", 5432, "app", "admin", "#16a34a");

        private static SavedConnection Created() => SavedConnection.Create("local", Details(), T0);

        [Fact]
        public void Create_trims_the_values_and_normalizes_name_and_color()
        {
            var details = new SavedConnectionDetails("  Prod db  ", ServerType.PostgreSQL, " db.example.com ", 5432, "   ", " admin ", " #16A34A ");

            var connection = SavedConnection.Create("owner-1", details, T0);

            Assert.Equal("Prod db", connection.Name);
            Assert.Equal("PROD DB", connection.NormalizedName);
            Assert.Equal("db.example.com", connection.ServerName);
            Assert.Null(connection.DatabaseName);
            Assert.Equal("admin", connection.UserName);
            Assert.Equal("#16a34a", connection.Color);
            Assert.Equal("owner-1", connection.OwnerId);
            Assert.Equal(T0, connection.CreatedAtUtc);
            Assert.Equal(T0, connection.UpdatedAtUtc);
            Assert.Null(connection.ProtectedPassword);
            Assert.NotEqual(Guid.Empty, connection.Id);
        }

        [Theory]
        [InlineData("blank name")]
        [InlineData("long name")]
        [InlineData("no server type")]
        [InlineData("blank server")]
        [InlineData("port 0")]
        [InlineData("port 65536")]
        [InlineData("long database")]
        [InlineData("blank user")]
        [InlineData("bad color")]
        public void Create_refuses_what_the_validator_refuses(string kind)
        {
            var details = Invalid(kind);

            Assert.ThrowsAny<ArgumentException>(() => SavedConnection.Create("local", details, T0));
        }

        [Fact]
        public void A_server_type_without_a_network_cannot_be_saved()
        {
            var details = Details() with { ServerType = ServerType.SQLite };
            var connection = Created();

            Assert.Throws<ArgumentException>(() => SavedConnection.Create("local", details, T0));
            Assert.Throws<ArgumentException>(() => connection.Update(details, T1));
        }

        // MongoDB runs without users unless its administrator switched them on.
        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        public void A_MongoDB_connection_needs_no_user_and_then_keeps_no_password(string userName)
        {
            var connection = SavedConnection.Create("local", Details() with { ServerType = ServerType.MongoDB, UserName = userName }, T0);

            Assert.Equal("", connection.UserName);
            Assert.ThrowsAny<ArgumentException>(() => connection.RememberPassword([1, 2, 3], T1));
            Assert.Null(connection.ProtectedPassword);
        }

        [Fact]
        public void Taking_the_user_away_forgets_the_password()
        {
            var details = Details() with { ServerType = ServerType.MongoDB };
            var connection = SavedConnection.Create("local", details, T0);
            connection.RememberPassword([1, 2, 3], T0);

            connection.Update(details with { UserName = "" }, T1);

            Assert.Null(connection.ProtectedPassword);
        }

        [Fact]
        public void Create_refuses_a_blank_owner()
        {
            Assert.ThrowsAny<ArgumentException>(() => SavedConnection.Create(" ", Details(), T0));
        }

        [Fact]
        public void Update_keeps_the_password_for_the_same_server_and_login()
        {
            var connection = Created();
            connection.RememberPassword([1, 2, 3], T0);

            connection.Update(Details() with { Name = "Renamed", ServerName = " DB.EXAMPLE.COM ", DatabaseName = "other", Color = null }, T1);

            Assert.Equal(new byte[] { 1, 2, 3 }, connection.ProtectedPassword);
            Assert.Equal("Renamed", connection.Name);
            Assert.Equal("DB.EXAMPLE.COM", connection.ServerName);
            Assert.Equal(T1, connection.UpdatedAtUtc);
            Assert.Equal(T0, connection.CreatedAtUtc);
        }

        [Theory]
        [InlineData("server type")]
        [InlineData("host")]
        [InlineData("port")]
        [InlineData("user")]
        [InlineData("user case")]
        public void Update_forgets_the_password_when_the_server_or_login_changes(string change)
        {
            var connection = Created();
            connection.RememberPassword([1, 2, 3], T0);

            connection.Update(Changed(change), T1);

            Assert.Null(connection.ProtectedPassword);
        }

        [Fact]
        public void A_refused_update_changes_nothing()
        {
            var connection = Created();
            connection.RememberPassword([1, 2, 3], T0);

            Assert.ThrowsAny<ArgumentException>(() => connection.Update(Details() with { Name = " ", ServerName = "other.example.com" }, T1));

            Assert.Equal("Prod", connection.Name);
            Assert.Equal("db.example.com", connection.ServerName);
            Assert.Equal(new byte[] { 1, 2, 3 }, connection.ProtectedPassword);
            Assert.Equal(T0, connection.UpdatedAtUtc);
        }

        [Fact]
        public void RememberPassword_and_ForgetPassword_set_the_time()
        {
            var connection = Created();

            connection.RememberPassword([9], T1);

            Assert.Equal(new byte[] { 9 }, connection.ProtectedPassword);
            Assert.Equal(T1, connection.UpdatedAtUtc);

            connection.ForgetPassword(T2);

            Assert.Null(connection.ProtectedPassword);
            Assert.Equal(T2, connection.UpdatedAtUtc);
        }

        [Fact]
        public void RememberPassword_refuses_an_empty_value()
        {
            var connection = Created();
            connection.RememberPassword([1], T0);

            Assert.ThrowsAny<ArgumentException>(() => connection.RememberPassword([], T1));

            Assert.Equal(new byte[] { 1 }, connection.ProtectedPassword);
        }

        [Fact]
        public void IsSameTarget_ignores_case_and_spaces_in_the_host_but_not_case_in_the_user()
        {
            var connection = Created();

            Assert.True(connection.IsSameTarget(ServerType.PostgreSQL, " DB.Example.com ", 5432, " admin "));
            Assert.False(connection.IsSameTarget(ServerType.PostgreSQL, "db.example.com", 5432, "Admin"));
            Assert.False(connection.IsSameTarget(ServerType.PostgreSQL, "db.example.com", 5433, "admin"));
        }

        [Theory]
        [InlineData("#16a34a", true)]
        [InlineData("#ABCDEF", true)]
        [InlineData("16a34a", false)]
        [InlineData("#16a34", false)]
        [InlineData("#16a34g", false)]
        [InlineData("#16a34a0", false)]
        public void IsHexColor_accepts_only_hash_and_six_hex_digits(string value, bool expected)
        {
            Assert.Equal(expected, SavedConnection.IsHexColor(value));
        }

        private static SavedConnectionDetails Invalid(string kind) => kind switch
        {
            "blank name" => Details() with { Name = "  " },
            "long name" => Details() with { Name = new string('a', SavedConnectionLimits.NameMaxLength + 1) },
            "no server type" => Details() with { ServerType = ServerType.None },
            "blank server" => Details() with { ServerName = " " },
            "port 0" => Details() with { Port = 0 },
            "port 65536" => Details() with { Port = 65536 },
            "long database" => Details() with { DatabaseName = new string('d', SavedConnectionLimits.DatabaseNameMaxLength + 1) },
            "blank user" => Details() with { UserName = " " },
            "bad color" => Details() with { Color = "green" },
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };

        private static SavedConnectionDetails Changed(string change) => change switch
        {
            "server type" => Details() with { ServerType = ServerType.MSSQLServer },
            "host" => Details() with { ServerName = "other.example.com" },
            "port" => Details() with { Port = 5433 },
            "user" => Details() with { UserName = "reader" },
            "user case" => Details() with { UserName = "Admin" },
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, null)
        };
    }
}

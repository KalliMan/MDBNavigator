using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleConnectErrorsTests
    {
        private static ConnectionSettings Settings(EncryptionMode mode = EncryptionMode.Prefer, int port = 0) => new()
        {
            ServerType = ServerType.Oracle,
            ServerName = "db",
            Port = port,
            UserName = "scott",
            Password = "secret",
            DatabaseName = "SALES",
            Encryption = ConnectionEncryption.Create(mode, false, null)
        };

        [Theory]
        [InlineData(1017, "The user name or the password is wrong.")]
        [InlineData(1005, "The user name or the password is wrong.")]
        [InlineData(1045, "This account may not sign in: it doesn't have the CREATE SESSION privilege.")]
        [InlineData(12505, "The server has no service \"SALES\". Its administrator can list the names with \"lsnrctl services\".")]
        [InlineData(12514, "The server has no service \"SALES\". Its administrator can list the names with \"lsnrctl services\".")]
        [InlineData(12541, "Nothing listens on db:1521. Check the host and the port.")]
        [InlineData(50000, "db:1521 didn't answer in time. Check the host and the port.")]
        [InlineData(12170, "No answer from db:1521. Check the host and the port.")]
        [InlineData(28000, "The account is locked. An administrator can unlock it.")]
        [InlineData(28001, "The password has expired. Change it with one of Oracle's own tools, or ask an administrator, then connect again.")]
        [InlineData(28009, "SYS can sign in only as SYSDBA, which this app doesn't support. Use another account.")]
        [InlineData(12660, "The server refuses Oracle's native encryption. To connect without it, set Encryption to \"Preferred\".")]
        public void A_failed_connect_has_words_of_its_own(int number, string expected) => Assert.Equal(expected, OracleConnectErrors.Describe(number, Settings()));

        [Fact]
        public void Another_error_keeps_the_drivers_text() => Assert.Null(OracleConnectErrors.Describe(942, Settings()));

        [Fact]
        public void A_port_that_does_not_answer_as_Oracle_names_the_TLS_port_only_without_TLS()
        {
            Assert.Contains("usually 2484", OracleConnectErrors.NoOracle(Settings()));
            Assert.Equal("db:2484 ended the connection.", OracleConnectErrors.NoOracle(Settings(EncryptionMode.VerifyFull, 2484)));
        }

        [Fact]
        public void The_number_of_the_innermost_exception_tells_what_happened()
        {
            var exception = new Numbered(50201, new Exception("between", new Numbered(12514, new Exception("no number"))));

            Assert.Equal(12514, OracleConnectErrors.NumberOf(exception));
            Assert.Equal(0, OracleConnectErrors.NumberOf(new InvalidOperationException()));
        }

        [Theory]
        [InlineData(28, true)]
        [InlineData(3113, true)]
        [InlineData(2399, true)]
        [InlineData(3135, true)]
        [InlineData(12537, true)]
        [InlineData(1017, false)]
        [InlineData(12541, false)]
        public void A_lost_connection_is_known_by_its_number(int number, bool lost) => Assert.Equal(lost, OracleConnectErrors.IsLostConnection(number));

        // The log takes the number (LoggedError), and 0 is none.
        [Fact]
        public void The_exception_carries_the_number_for_the_log()
        {
            Assert.Equal(1017, new OracleDatabaseException("x", 1017).Data[OracleDatabaseException.NumberKey]);
            Assert.Empty(new OracleDatabaseException("x", 0).Data);
        }

        // As the driver's NetworkException: an exception with a public Number.
        private sealed class Numbered : Exception
        {
            public Numbered(int number, Exception inner) : base("numbered", inner) => Number = number;

            public int Number { get; }
        }
    }
}

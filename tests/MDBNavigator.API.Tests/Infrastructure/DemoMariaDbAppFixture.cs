namespace MDBNavigator.API.Tests.Infrastructure
{
    // The demo with a second sample database, the MariaDB of MariaDbAppFixture, which makes this app.
    public sealed class DemoMariaDbAppFixture : DemoAppFixture
    {
        public const string MariaDbConnectionName = "Smoke MariaDB sample";

        private readonly string _host;
        private readonly int _port;

        public DemoMariaDbAppFixture(string host, int port)
        {
            _host = host;
            _port = port;
        }

        protected override IReadOnlyDictionary<string, string> AppSettings() => new Dictionary<string, string>(base.AppSettings())
        {
            ["Demo:MySqlConnection:Name"] = MariaDbConnectionName,
            ["Demo:MySqlConnection:ServerName"] = _host,
            ["Demo:MySqlConnection:Port"] = _port.ToString(),
            ["Demo:MySqlConnection:UserName"] = MySqlServerFixture.RootUser,
            ["Demo:MySqlConnection:Password"] = MySqlServerFixture.RootPassword,
            ["Demo:MySqlConnection:DatabaseName"] = MySqlServerFixture.Database,
        };
    }
}

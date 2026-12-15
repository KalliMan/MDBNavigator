namespace MDBNavigator.API.Tests.Infrastructure
{
    // The demo with a second sample database, the MS SQL Server of SqlServerAppFixture, which makes this app.
    public sealed class DemoSqlServerAppFixture : DemoAppFixture
    {
        public const string SqlServerConnectionName = "Smoke SQL Server sample";

        private readonly string _host;
        private readonly int _port;

        public DemoSqlServerAppFixture(string host, int port)
        {
            _host = host;
            _port = port;
        }

        protected override IReadOnlyDictionary<string, string> AppSettings() => new Dictionary<string, string>(base.AppSettings())
        {
            ["Demo:SqlServerConnection:Name"] = SqlServerConnectionName,
            ["Demo:SqlServerConnection:ServerName"] = _host,
            ["Demo:SqlServerConnection:Port"] = _port.ToString(),
            ["Demo:SqlServerConnection:UserName"] = SqlServerAppFixture.SaUser,
            ["Demo:SqlServerConnection:Password"] = SqlServerAppFixture.SaPassword,
            ["Demo:SqlServerConnection:DatabaseName"] = SqlServerAppFixture.Database,
        };
    }
}

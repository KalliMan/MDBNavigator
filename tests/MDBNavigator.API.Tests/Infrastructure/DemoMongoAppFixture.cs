namespace MDBNavigator.API.Tests.Infrastructure
{
    // The demo with the server of MongoServerFixture, which makes this app, as a second sample database (MongoDemoTests). Also for a guest
    // who tries to write (MongoGuestWriteTests): the last of the refused commands ends the session, which proves that each of them was
    // counted.
    public sealed class DemoMongoAppFixture : DemoAppFixture
    {
        public const string MongoDbConnectionName = "Smoke MongoDB sample";

        private readonly string _host;
        private readonly int _port;

        public DemoMongoAppFixture(string host, int port)
        {
            _host = host;
            _port = port;
        }

        protected override IReadOnlyDictionary<string, string> AppSettings() => new Dictionary<string, string>(base.AppSettings())
        {
            ["Demo:ViolationsBeforeBlock"] = MongoGuestWriteTests.Writes.Length.ToString(),
            ["RateLimiting:QueriesPerMinute"] = "1000",
            ["Demo:MongoDbConnection:Name"] = MongoDbConnectionName,
            ["Demo:MongoDbConnection:ServerName"] = _host,
            ["Demo:MongoDbConnection:Port"] = _port.ToString(),
            ["Demo:MongoDbConnection:UserName"] = MongoServerFixture.RootUser,
            ["Demo:MongoDbConnection:Password"] = MongoServerFixture.RootPassword,
            ["Demo:MongoDbConnection:DatabaseName"] = MongoServerFixture.Database,
        };
    }
}

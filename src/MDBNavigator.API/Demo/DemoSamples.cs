using MDBNavigator.Accounts.Demo;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.API.Demo
{
    // One sample database of the demo: which kind of server it is, and how to reach it.
    public record DemoSample(ServerType ServerType, DemoConnectionOptions Connection);

    // The sample databases a demo guest is connected to, PostgreSQL first. Here rather than in DemoOptions, because the
    // Accounts module doesn't know ServerType.
    public static class DemoSamples
    {
        public static IReadOnlyList<DemoSample> Of(DemoOptions demo)
        {
            var samples = new List<DemoSample> { new(ServerType.PostgreSQL, demo.Connection) };
            if (demo.HasSqlServer)
            {
                samples.Add(new(ServerType.MSSQLServer, demo.SqlServerConnection));
            }
            if (demo.HasMySql)
            {
                samples.Add(new(ServerType.MySQL, demo.MySqlConnection));
            }
            if (demo.HasMongoDb)
            {
                samples.Add(new(ServerType.MongoDB, demo.MongoDbConnection));
            }
            return samples;
        }

        // serverType: as in the connect request. Null or empty: PostgreSQL. Null for a name that is unknown, or a sample
        // the demo doesn't have.
        public static DemoSample? Find(DemoOptions demo, string? serverType)
        {
            if (string.IsNullOrEmpty(serverType))
            {
                return Of(demo)[0];
            }
            return ServerTypes.TryParse(serverType, out var type)
                ? Of(demo).FirstOrDefault(sample => sample.ServerType == type)
                : null;
        }
    }
}

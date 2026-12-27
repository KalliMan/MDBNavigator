using MDBNavigator.Accounts.Demo;
using MDBNavigator.API.Demo;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.API.Tests
{
    // Which sample databases the demo offers (DemoSamples): no server needed.
    public class DemoSamplesTests
    {
        private static DemoOptions Options(string sampleProfiles, string sqlServerProfile = "mssql", string mySqlProfile = "mariadb", string mongoDbProfile = "ferretdb") => new()
        {
            SampleProfiles = sampleProfiles,
            SqlServerConnection = new() { ServerName = "sql-server", Profile = sqlServerProfile },
            MySqlConnection = new() { ServerName = "maria-db", Profile = mySqlProfile },
            MongoDbConnection = new() { ServerName = "ferret-db", Profile = mongoDbProfile },
        };

        private static ServerType[] Offered(DemoOptions demo) => DemoSamples.Of(demo).Select(sample => sample.ServerType).ToArray();

        [Fact]
        public void Without_a_server_name_there_is_no_further_sample()
        {
            var demo = new DemoOptions { SampleProfiles = "*" };

            Assert.Equal([ServerType.PostgreSQL], Offered(demo));
        }

        [Fact]
        public void A_sample_without_a_profile_is_always_offered()
        {
            var demo = Options(sampleProfiles: "", sqlServerProfile: "", mySqlProfile: "", mongoDbProfile: "");

            Assert.Equal([ServerType.PostgreSQL, ServerType.MSSQLServer, ServerType.MySQL, ServerType.MongoDB], Offered(demo));
        }

        [Theory]
        [InlineData("", false, false, false)]
        [InlineData("mssql", true, false, false)]
        [InlineData("mariadb", false, true, false)]
        [InlineData("ferretdb", false, false, true)]
        [InlineData("mssql, mariadb", true, true, false)]
        [InlineData("mariadb,mssql", true, true, false)]
        [InlineData("mssql,mariadb,ferretdb", true, true, true)]
        [InlineData("*", true, true, true)]
        [InlineData("mysql", false, false, false)]
        public void A_sample_is_offered_when_its_profile_is_in_the_list(string sampleProfiles, bool sqlServer, bool mySql, bool mongoDb)
        {
            var demo = Options(sampleProfiles);

            Assert.Equal(sqlServer, demo.HasSqlServer);
            Assert.Equal(mySql, demo.HasMySql);
            Assert.Equal(mongoDb, demo.HasMongoDb);
            Assert.Equal(1 + (sqlServer ? 1 : 0) + (mySql ? 1 : 0) + (mongoDb ? 1 : 0), DemoSamples.Of(demo).Count);
        }

        [Theory]
        [InlineData(null, ServerType.PostgreSQL)]
        [InlineData("", ServerType.PostgreSQL)]
        [InlineData("PostgreSQL", ServerType.PostgreSQL)]
        [InlineData("MySQL", ServerType.MySQL)]
        [InlineData("MongoDB", ServerType.MongoDB)]
        public void A_sample_is_found_by_its_server_type(string? name, ServerType expected)
        {
            Assert.Equal(expected, DemoSamples.Find(Options("mariadb,ferretdb"), name)?.ServerType);
        }

        [Theory]
        [InlineData("MS SQL Server")]
        [InlineData("MongoDB")]
        [InlineData("x")]
        public void An_absent_or_unknown_sample_is_not_found(string name)
        {
            Assert.Null(DemoSamples.Find(Options("mariadb"), name));
        }
    }
}

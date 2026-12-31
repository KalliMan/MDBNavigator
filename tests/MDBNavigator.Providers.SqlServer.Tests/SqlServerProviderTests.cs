using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // What the provider says it can do.
    public class SqlServerProviderTests
    {
        [Fact]
        public void The_provider_is_for_SQL_Server_and_declares_what_is_built()
        {
            var provider = new SqlServerProvider();

            Assert.Equal(ServerType.MSSQLServer, provider.ServerType);
            Assert.Equal(
                [DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant, DatabaseFeature.Diagram,
                    DatabaseFeature.Plan, DatabaseFeature.ServerActivity, DatabaseFeature.EditData, DatabaseFeature.CopyTable, DatabaseFeature.ImportCsv,
                    DatabaseFeature.CopyToOtherTypes, DatabaseFeature.CopyFromOtherTypes, DatabaseFeature.DatabaseScripts],
                provider.Features.Order());
        }
    }
}

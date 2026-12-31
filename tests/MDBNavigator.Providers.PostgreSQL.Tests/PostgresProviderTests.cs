using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    // What the provider says it can do.
    public class PostgresProviderTests
    {
        [Fact]
        public void The_provider_is_for_PostgreSQL_and_declares_what_is_built()
        {
            var provider = new PostgresProvider();

            Assert.Equal(ServerType.PostgreSQL, provider.ServerType);
            Assert.Equal(
                [DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant, DatabaseFeature.Diagram,
                    DatabaseFeature.Plan, DatabaseFeature.ServerActivity, DatabaseFeature.CancelQuery, DatabaseFeature.EditData, DatabaseFeature.CopyTable, DatabaseFeature.ImportCsv, DatabaseFeature.CopyToOtherTypes,
                    DatabaseFeature.CopyFromOtherTypes, DatabaseFeature.DatabaseScripts],
                provider.Features.Order());
        }
    }
}

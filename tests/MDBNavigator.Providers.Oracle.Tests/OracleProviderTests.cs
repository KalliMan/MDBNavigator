using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleProviderTests
    {
        [Fact]
        public void What_is_built_is_offered_beyond_browsing()
        {
            var provider = new OracleProvider();

            Assert.Equal(ServerType.Oracle, provider.ServerType);
            Assert.Equal([DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant, DatabaseFeature.Diagram, DatabaseFeature.Plan,
                DatabaseFeature.ServerActivity, DatabaseFeature.CancelQuery, DatabaseFeature.EditData, DatabaseFeature.CopyTable, DatabaseFeature.ImportCsv,
                DatabaseFeature.CopyToOtherTypes, DatabaseFeature.CopyFromOtherTypes], provider.Features.Order());
        }
    }
}

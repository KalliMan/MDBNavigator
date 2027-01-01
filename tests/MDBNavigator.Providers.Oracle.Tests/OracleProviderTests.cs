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
            Assert.Equal([DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant, DatabaseFeature.Diagram, DatabaseFeature.Plan], provider.Features.Order());
        }

        // A part that isn't built refuses; it never answers as if there were nothing.
        [Fact]
        public void A_part_that_is_not_built_refuses()
        {
            (Action Ask, DatabaseFeature Feature)[] parts =
            [
                (() => new OracleActivityReader().GetSessions(), DatabaseFeature.ServerActivity),
                (() => new OracleActivityReader().CancelQuery(1, null), DatabaseFeature.CancelQuery),
                (() => new OracleTableEditor().GetRows("SCOTT", "T", null, 100, 100), DatabaseFeature.EditData),
                (() => new OracleTableCopier().CopyFrom(null!, null!, _ => Task.CompletedTask, _ => Task.CompletedTask), DatabaseFeature.CopyTable),
                (() => new OracleTableImporter().BuildScript(null!, [], false), DatabaseFeature.ImportCsv),
                (() => new OracleTransferReader().Describe("SCOTT", "T"), DatabaseFeature.CopyToOtherTypes),
                (() => new OracleTransferWriter().Review(null!, null!), DatabaseFeature.CopyFromOtherTypes),
                (() => new OracleTableSetWriter().ReadKeys("SCOTT", ["T"]), DatabaseFeature.CopyFromOtherTypes),
                (() => new OracleObjectConverter().ReadSource(default, "SCOTT", "T"), DatabaseFeature.CopyFromOtherTypes),
            ];

            foreach (var (ask, feature) in parts)
            {
                var refused = Assert.Throws<FeatureNotAvailableException>(ask);
                Assert.Equal(feature, refused.Feature);
                Assert.Equal("Not available for Oracle.", refused.Message);
            }
        }
    }
}

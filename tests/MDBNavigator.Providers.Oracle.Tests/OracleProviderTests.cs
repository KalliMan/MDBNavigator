using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using System.Net;

namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleProviderTests
    {
        [Fact]
        public void Only_running_queries_is_offered_beyond_browsing()
        {
            var provider = new OracleProvider();

            Assert.Equal(ServerType.Oracle, provider.ServerType);
            Assert.Equal([DatabaseFeature.RunQueries], provider.Features);
        }

        // A part that isn't built refuses; it never answers as if there were nothing.
        [Fact]
        public async Task A_part_that_is_not_built_refuses()
        {
            await using var connection = new OracleConnection();
            var schema = new OracleSchemaReader(connection, "SCOTT");
            var settings = new ConnectionSettings { ServerType = ServerType.Oracle, ServerName = "127.0.0.1", DatabaseName = "FREEPDB1", UserName = "scott", Password = "tiger" };
            var runner = new OracleQueryRunner(connection, new OracleConnections(settings, [IPAddress.Loopback]), new OracleSession(1, 1, ""));
            (Action Ask, DatabaseFeature Feature)[] parts =
            [
                (() => schema.GetDiagram(), DatabaseFeature.Diagram),
                (() => schema.GetCompletionSchema(), DatabaseFeature.Autocomplete),
                (() => schema.GetIndexKeys(["T"]), DatabaseFeature.Assistant),
                (() => runner.StreamPlan("select 1 from dual", analyze: false), DatabaseFeature.Plan),
                (() => new OracleScriptGenerator().GetDropTableScript("SCOTT", "T"), DatabaseFeature.Scripts),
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

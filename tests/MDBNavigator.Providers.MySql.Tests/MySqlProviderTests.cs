using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableData;
using MDBNavigator.Providers.Abstractions.TableImport;
using MySqlConnector;
using System.Net;

namespace MDBNavigator.Providers.MySql.Tests
{
    // What the provider says it can do, and that every part not built yet refuses with the feature's name.
    public class MySqlProviderTests
    {
        private static readonly MySqlServerInfo Server = new(false, new Version(8, 4, 13));

        [Fact]
        public void The_provider_is_for_MySQL_and_declares_running_queries_only()
        {
            var provider = new MySqlProvider();

            Assert.Equal(ServerType.MySQL, provider.ServerType);
            Assert.Equal([DatabaseFeature.RunQueries], provider.Features.ToArray());
        }

        private static async Task AssertRefuses(DatabaseFeature feature, Func<Task> call)
        {
            var exception = await Assert.ThrowsAsync<FeatureNotAvailableException>(call);

            Assert.Equal(feature, exception.Feature);
            Assert.Equal("Not available for MySQL.", exception.Message);
        }

        private static void AssertRefuses(DatabaseFeature feature, Action call)
        {
            var exception = Assert.Throws<FeatureNotAvailableException>(call);

            Assert.Equal(feature, exception.Feature);
            Assert.Equal("Not available for MySQL.", exception.Message);
        }

        [Fact]
        public async Task The_schema_reader_refuses_the_diagram_and_the_completion_schema()
        {
            await using var connection = new MySqlConnection();
            var reader = new MySqlSchemaReader(connection, Server);

            await AssertRefuses(DatabaseFeature.Diagram, () => reader.GetDiagram());
            await AssertRefuses(DatabaseFeature.Autocomplete, () => reader.GetCompletionSchema());
        }

        [Fact]
        public async Task The_script_generator_refuses_everything()
        {
            var scripts = new MySqlScriptGenerator();

            AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetTopNTableRecordsScript("s", "t", 10));
            AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetCreateNewTableScript("s"));
            await AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetCreateTableScript("s", "t"));
            AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetDropTableScript("s", "t"));
            await AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetInsertTableScript("s", "t"));
            AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetCreateStoredProcedureScript("s"));
            AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetCreateFunctionScript("s"));
            await AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetProcedureDefinition("s", "p"));
            await AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetDropProcedureScript("s", "p"));
            await AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetViewDefinition("s", "v"));
            AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetCreateViewScript("s"));
            AssertRefuses(DatabaseFeature.Scripts, () => scripts.GetDropViewScript("s", "v"));
        }

        [Fact]
        public async Task The_query_runner_refuses_plans()
        {
            // Nothing is sent: a connection that was never opened, and a data source that is never asked for one.
            await using var connection = new MySqlConnection();
            await using var dataSource = new MySqlDataSource("Server=127.0.0.1");
            var runner = new MySqlQueryRunner(connection, dataSource, Server);

            AssertRefuses(DatabaseFeature.Plan, () => runner.StreamPlan("select 1", false));
        }

        [Fact]
        public async Task The_activity_reader_refuses_everything()
        {
            var activity = new MySqlActivityReader();

            await AssertRefuses(DatabaseFeature.ServerActivity, () => activity.GetSessions());
            await AssertRefuses(DatabaseFeature.ServerActivity, () => activity.GetLocks());
            await AssertRefuses(DatabaseFeature.ServerActivity, () => activity.GetTableSizes());
            await AssertRefuses(DatabaseFeature.CancelQuery, () => activity.CancelQuery(1));
            await AssertRefuses(DatabaseFeature.ServerActivity, () => activity.TerminateSession(1, null));
        }

        [Fact]
        public async Task The_table_editor_refuses_everything()
        {
            var editor = new MySqlTableEditor();

            await AssertRefuses(DatabaseFeature.EditData, () => editor.GetRows("s", "t", null, 10, 10));
            await AssertRefuses(DatabaseFeature.EditData, () => editor.BuildScript("s", "t", []));
            await AssertRefuses(DatabaseFeature.EditData, () => editor.Apply("s", "t", []));
        }

        [Fact]
        public async Task The_table_copier_refuses()
        {
            var copier = new MySqlTableCopier();

            await AssertRefuses(DatabaseFeature.CopyTable, () => copier.CopyFrom(null!, null!, _ => Task.CompletedTask, _ => Task.CompletedTask));
        }

        [Fact]
        public async Task The_table_importer_refuses_everything()
        {
            var importer = new MySqlTableImporter();

            await AssertRefuses(DatabaseFeature.ImportCsv, () => importer.BuildScript(null!, [], false));
            await AssertRefuses(DatabaseFeature.ImportCsv, () => importer.Import(null!, AsyncEnumerable.Empty<string?[]>()));
        }
    }
}

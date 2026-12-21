using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableData;
using MDBNavigator.Providers.Abstractions.TableImport;
using System.Net;

namespace MDBNavigator.Providers.MySql.Tests
{
    // What the provider says it can do, and that every part not built yet refuses with the feature's name.
    public class MySqlProviderTests
    {
        [Fact]
        public void The_provider_is_for_MySQL_and_declares_what_is_built()
        {
            var provider = new MySqlProvider();

            Assert.Equal(ServerType.MySQL, provider.ServerType);
            Assert.Equal(
                [DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant, DatabaseFeature.Diagram,
                    DatabaseFeature.Plan],
                provider.Features.Order());
        }

        private static async Task AssertRefuses(DatabaseFeature feature, Func<Task> call)
        {
            var exception = await Assert.ThrowsAsync<FeatureNotAvailableException>(call);

            Assert.Equal(feature, exception.Feature);
            Assert.Equal("Not available for MySQL.", exception.Message);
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

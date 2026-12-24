using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.API.Tests
{
    // The first line of the assistant's schema text by database type: pure.
    public class AssistantSearchPathLabelTests
    {
        [Theory]
        [InlineData(ServerType.PostgreSQL, "search_path: sales, dbo")]
        [InlineData(ServerType.MSSQLServer, "default schemas: sales, dbo")]
        [InlineData(ServerType.MySQL, "database: sales, dbo")]
        [InlineData(ServerType.SQLite, "schema: sales, dbo")]
        public void The_first_line_is_in_the_databases_words(ServerType serverType, string expected)
        {
            var schema = new CompletionSchema { SearchPath = ["sales", "dbo"], Schemas = [], Relations = [], Functions = [], Truncated = false };

            var text = AssistantSchemaText.Build(schema, "", 5000, AssistantPrompts.SearchPathLabel(serverType));

            Assert.Equal(expected, text.Text.Split('\n')[0]);
        }
    }
}

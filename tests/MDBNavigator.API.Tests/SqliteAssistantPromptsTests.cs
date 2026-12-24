using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.API.Tests
{
    // The assistant's prompts for SQLite: pure.
    public class SqliteAssistantPromptsTests
    {
        private static AssistantPrompt Prompt(AssistantTask task, bool isReadOnly = true)
            => AssistantPrompts.For(ServerType.SQLite, task, "S", "Q", "SQL", "E", "SQLite 3.54", isReadOnly);

        [Fact]
        public void The_opening_says_what_SQLite_and_the_app_do_not_have()
        {
            var write = Prompt(AssistantTask.Write);

            Assert.StartsWith("You are the SQL assistant inside MDBNavigator, a database client. The database is a SQLite 3.54 file; write SQL for SQLite 3.54. "
                + "SQLite has no date, time or boolean types: such columns hold text or numbers, whatever type is declared, so use date(), datetime(), strftime() and unixepoch() on them. "
                + "It has no stored procedures, no user-defined functions and no variables, and it limits rows with LIMIT. "
                + "This app refuses ATTACH, DETACH, VACUUM, CREATE VIRTUAL TABLE, extensions and every PRAGMA that changes a setting. "
                + "The file is read-only here: a statement that changes data or the schema fails, except on temporary tables. When the request needs one, say so. "
                + "The schema below lists its tables and views with their columns; use only names from it, and quote names that need quoting with double quotes, "
                + "without \"main.\" in front, and texts with single quotes only. ", write.System);
            // The user's part is the same for every server type.
            Assert.Equal("Schema:\nS\n\nRequest:\nQ", write.User);
        }

        [Fact]
        public void A_file_that_can_be_changed_is_not_called_read_only()
        {
            Assert.DoesNotContain("read-only here", Prompt(AssistantTask.Write, isReadOnly: false).System);
        }

        [Theory]
        [InlineData(AssistantTask.Write)]
        [InlineData(AssistantTask.Explain)]
        [InlineData(AssistantTask.Fix)]
        public void No_other_database_is_named(AssistantTask task)
        {
            var system = Prompt(task).System;

            Assert.All(new[] { "PostgreSQL", "SQL Server", "T-SQL", "MySQL" }, name => Assert.DoesNotContain(name, system));
        }

        [Fact]
        public void Fix_names_the_product()
        {
            Assert.Contains("The user's SQL failed with the SQLite 3.54 error shown.", Prompt(AssistantTask.Fix).System);
        }

        // Only SQLite's prompt reads it.
        [Theory]
        [InlineData(ServerType.PostgreSQL)]
        [InlineData(ServerType.MSSQLServer)]
        [InlineData(ServerType.MySQL)]
        public void The_other_prompts_ignore_whether_the_connection_is_read_only(ServerType serverType)
        {
            Assert.Equal(AssistantPrompts.For(serverType, AssistantTask.Fix, "S", "Q", "SQL", "E"),
                AssistantPrompts.For(serverType, AssistantTask.Fix, "S", "Q", "SQL", "E", isReadOnly: true));
        }
    }
}

using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.API.Tests
{
    // The assistant's prompts for Oracle: pure.
    public class OracleAssistantPromptsTests
    {
        private static AssistantPrompt Prompt(AssistantTask task, string? versionNotes = "It is old.")
            => AssistantPrompts.For(ServerType.Oracle, task, "S", "Q", "SQL", "E", "Oracle Database 19", versionNotes: versionNotes);

        [Fact]
        public void The_opening_says_what_is_different_in_Oracle()
        {
            var write = Prompt(AssistantTask.Write);

            Assert.StartsWith("You are the SQL assistant inside MDBNavigator, a database client. The database is Oracle Database 19; write SQL or PL/SQL for Oracle Database 19. "
                + "It is old. An empty text is NULL in Oracle, so test for it with IS NULL and never with = ''. ", write.System);
            Assert.Contains("use only names from it, and write names that are all capitals without quotes, put every other name and every reserved word in double quotes, "
                + "in exactly its case, and leave the schema's name out. ", write.System);
            // The user's part is the same for every server type.
            Assert.Equal("Schema:\nS\n\nRequest:\nQ", write.User);
        }

        // Reading them counts as using a pack that has to be paid for (docs/specs/oracle.md, decision 13).
        [Theory]
        [InlineData(AssistantTask.Write)]
        [InlineData(AssistantTask.Explain)]
        [InlineData(AssistantTask.Fix)]
        [InlineData(AssistantTask.ExplainPlan)]
        public void The_paid_packs_are_never_to_be_suggested(AssistantTask task)
        {
            var system = Prompt(task).System;

            Assert.Contains("Never suggest what needs a paid pack of Oracle", system);
            Assert.All(new[] { "Active Session History", "DBA_HIST", "SQL Monitor", "DBMS_SQLTUNE", "DBMS_ADDM" }, name => Assert.Contains(name, system));
            Assert.All(new[] { "PostgreSQL", "SQL Server", "T-SQL", "MySQL" }, name => Assert.DoesNotContain(name, system));
        }

        [Fact]
        public void A_version_without_notes_has_no_gap_in_the_text()
            => Assert.Contains("for Oracle Database 19. An empty text", Prompt(AssistantTask.Write, versionNotes: null).System);

        [Fact]
        public void Fix_names_the_product()
            => Assert.Contains("The user's SQL failed with the Oracle Database 19 error shown.", Prompt(AssistantTask.Fix).System);

        // Only Oracle's prompt reads them.
        [Theory]
        [InlineData(ServerType.PostgreSQL)]
        [InlineData(ServerType.MSSQLServer)]
        [InlineData(ServerType.MySQL)]
        [InlineData(ServerType.SQLite)]
        [InlineData(ServerType.MongoDB)]
        public void The_other_prompts_ignore_the_notes(ServerType serverType)
            => Assert.Equal(AssistantPrompts.For(serverType, AssistantTask.Fix, "S", "Q", "SQL", "E"),
                AssistantPrompts.For(serverType, AssistantTask.Fix, "S", "Q", "SQL", "E", versionNotes: "It is old."));
    }
}

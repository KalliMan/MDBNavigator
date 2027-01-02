using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // The scripts that need no server. The others are tested against real ones (OracleScriptTests, OracleScriptRoundTripTests).
    public class OracleScriptGeneratorTests
    {
        private static readonly OracleScriptGenerator Scripts = new(new OracleConnection(), "SCOTT");

        [Fact]
        public void Names_are_written_as_Oracles_users_do()
        {
            Assert.Equal("SELECT * FROM EMP FETCH FIRST 100 ROWS ONLY;", Scripts.GetTopNTableRecordsScript("SCOTT", "EMP", 100));
            Assert.Equal("SELECT * FROM \"Emp x\";", Scripts.GetTopNTableRecordsScript("SCOTT", "Emp x", -1));
            Assert.Equal("SELECT * FROM EMP;", Scripts.GetTopNTableRecordsScript("SCOTT", "EMP", null));
            Assert.Equal("DROP TABLE \"ORDER\";", Scripts.GetDropTableScript("SCOTT", "ORDER"));
            Assert.Equal("DROP VIEW V;", Scripts.GetDropViewScript("SCOTT", "V"));
            Assert.Equal("DROP PACKAGE \"BODY\";", Scripts.GetDropPackageScript("SCOTT", "BODY"));
        }

        [Fact]
        public void The_templates_are_read_as_whole_statements()
        {
            (string Script, int Count)[] templates =
            [
                (Scripts.GetCreateNewTableScript("SCOTT"), 1), (Scripts.GetCreateStoredProcedureScript("SCOTT"), 1), (Scripts.GetCreateFunctionScript("SCOTT"), 1),
                (Scripts.GetCreateViewScript("SCOTT"), 1), (Scripts.GetCreatePackageScript("SCOTT"), 2)
            ];

            foreach (var (script, count) in templates)
            {
                var read = OracleScriptSplitter.Split(script);
                Assert.Equal(count, read.Statements.Count);
                Assert.Empty(read.Notes);
                Assert.DoesNotContain('\r', script);
            }
        }

        [Fact]
        public async Task Another_schema_is_refused_before_the_server_is_asked()
        {
            Assert.Throws<ArgumentException>(() => Scripts.GetDropTableScript("scott", "EMP"));
            Assert.Throws<ArgumentException>(() => Scripts.GetCreateNewTableScript("HR"));
            Assert.Throws<ArgumentException>(() => Scripts.GetCreatePackageScript(""));
            await Assert.ThrowsAsync<ArgumentException>(() => Scripts.GetCreateTableScript("HR", "EMP"));
            await Assert.ThrowsAsync<ArgumentException>(() => Scripts.GetPackageDefinition("HR", "P"));
            await Assert.ThrowsAsync<ArgumentException>(() => ((IScriptGenerator)Scripts).GetDropViewScript("HR", "V", CancellationToken.None));
        }

        // A line break and a slash in a name stay inside its quotes.
        [Fact]
        public void A_name_with_a_line_of_only_a_slash_is_one_name()
            => Assert.Equal("DROP TABLE \"a\n/\nDROP TABLE b\";", Scripts.GetDropTableScript("SCOTT", "a\n/\nDROP TABLE b"));
    }
}

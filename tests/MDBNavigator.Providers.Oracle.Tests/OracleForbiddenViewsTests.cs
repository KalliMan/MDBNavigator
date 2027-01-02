using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // Reading these counts as using a paid Oracle pack, which the customer may have to pay for (docs/specs/oracle.md, decision 13). So the
    // provider never names them. Checked on 2027-01-01 against the lists of the Diagnostics Pack, the Tuning Pack and Real Application Testing in
    // Oracle's "Database Licensing Information User Manual" for 19c, 21c and 26ai. Some names are free in part, and are here all the same: six of
    // the DBA_HIST_ views, DBA_ADVISOR_ and DBMS_ADVISOR without ADDM and the tuning advisors, and DBMS_SQLTUNE for SQL tuning sets.
    // V$ views are written without their V: GV$SQL_MONITOR and V_$SQL_MONITOR are the same view.
    public class OracleForbiddenViewsTests
    {
        private static readonly string[] Forbidden =
        [
            "$ACTIVE_SESSION_HISTORY", "X$ASH", "DBA_HIST_", "DBA_ADDM_", "DBA_ADVISOR_", "DBA_STREAMS_TP_", "DBMS_ADDM", "DBMS_ADVISOR",
            "DBMS_AWRHUB", "DBMS_PERF", "DBMS_UMF", "DBMS_WORKLOAD_",
            "$SQL_MONITOR", "$SQL_PLAN_MONITOR", "DBMS_AUTO_SQLTUNE", "DBMS_SQL_MONITOR", "DBMS_SQLTUNE", "DBMS_SQLPA",
            // Not in the manual by name: the same data as DBA_HIST_, and its "underlying tables".
            "CDB_HIST_", "AWR_PDB_", "AWR_ROOT_", "WRH$_"
        ];

        [Fact]
        public void The_provider_names_nothing_of_a_paid_pack()
        {
            var files = Directory.EnumerateFiles(ProviderFolder(), "*.cs", SearchOption.AllDirectories)
                .Where(file => !Path.GetRelativePath(ProviderFolder(), file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
                .ToList();

            Assert.NotEmpty(files);
            var found = from file in files
                        let text = File.ReadAllText(file)
                        from name in Forbidden
                        where text.Contains(name, StringComparison.OrdinalIgnoreCase)
                        select $"{Path.GetFileName(file)}: {name}";
            Assert.Empty(found);
        }

        // A session's current schema is the one opened in the tree, and a name without a schema is looked for there first. A view ALL_SOURCE of
        // that schema's owner would then stand in for Oracle's, and could run their code with the rights of whoever opens it. So every
        // dictionary view is named with SYS. Lines of comment are left out; DUAL in capitals is in scripts for the user, who runs them.
        [Fact]
        public void The_provider_reads_the_dictionary_only_from_sys()
        {
            var found = from file in Directory.EnumerateFiles(ProviderFolder(), "*.cs", SearchOption.AllDirectories)
                        where !Path.GetRelativePath(ProviderFolder(), file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")
                        let code = string.Join('\n', File.ReadLines(file).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)))
                        from match in Regex.Matches(code, @"\b(?i:from|join)\s+((?i:all_|user_|dba_|v\$|gv\$)[\w$]+|dual\b)")
                        select $"{Path.GetFileName(file)}: {match.Value}";
            Assert.Empty(found);
        }

        // Found through this source file's own path, as ProjectReferenceTests finds src/.
        private static string ProviderFolder([CallerFilePath] string path = "")
        {
            var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MDBNavigator.slnx")))
            {
                directory = directory.Parent;
            }

            return Path.Combine(directory?.FullName ?? throw new InvalidOperationException($"MDBNavigator.slnx not found above {path}."),
                "src", "Providers", "MDBNavigator.Providers.Oracle");
        }
    }
}

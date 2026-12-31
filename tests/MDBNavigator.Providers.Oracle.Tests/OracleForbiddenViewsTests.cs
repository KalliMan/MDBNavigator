using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // Reading these counts as using a paid Oracle pack, which the customer may have to pay for (docs/specs/oracle.md, decision 13). So the
    // provider never names them. GV$ views are caught by their V$ names.
    public class OracleForbiddenViewsTests
    {
        private static readonly string[] Forbidden =
        [
            "V$ACTIVE_SESSION_HISTORY", "DBA_HIST_", "DBMS_WORKLOAD_REPOSITORY", "V$SQL_MONITOR", "V$SQL_PLAN_MONITOR", "DBMS_SQL_MONITOR",
            "DBMS_SQLTUNE", "DBMS_ADDM"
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

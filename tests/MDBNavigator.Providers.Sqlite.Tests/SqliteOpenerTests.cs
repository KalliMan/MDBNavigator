using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Every connection must come from SqliteFileConnection, which sets the locks, and no file of the folder may be opened with .NET's
    // own file classes, which would drop SQLite's locks on Linux. The words are looked for in the source, comments left out.
    public class SqliteOpenerTests
    {
        [Theory]
        [InlineData(@"new SqliteConnection\(", "SqliteFileConnection.cs")]
        [InlineData(@"SqliteConnection\??\s+\w+\s*=\s*new\s*\(", null)]
        [InlineData(@"SqliteFactory|sqlite3_open|sqlite3_backup|sqlite3_deserialize", null)]
        // The startup's probe file, next to the app's own database.
        [InlineData(@"FileStream\(", "SqliteFolder.cs")]
        [InlineData(@"File\.(Open|Read|Copy|Write|Append|Create)|\.Open(Read|Text|Write)\b|new\s+(StreamReader|BinaryReader)|MemoryMappedFile", null)]
        public void A_file_is_opened_in_one_place(string pattern, string? onlyIn)
        {
            // Once, not only in one file.
            Assert.Equal(onlyIn is null ? [] : [onlyIn], Files(pattern));
        }

        // Without temp. a file's own table of that name is read in the function's place, and a virtual one costs any amount of time and memory.
        [Fact]
        public void The_functions_of_the_catalog_are_named_with_temp()
        {
            Assert.Empty(Files(@"(?<!temp\.|[\w""])(pragma_[a-z_]+|json_each)\b"));
            Assert.Contains("SqliteSchemaReader.cs", Files(@"temp\.(pragma_[a-z_]+|json_each)\b"));
        }

        // The file of each line of the provider with the pattern in it.
        private static List<string> Files(string pattern)
        {
            var project = Path.Combine(TestFolder(), "..", "..", "src", "Providers", "MDBNavigator.Providers.Sqlite");
            return Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
                .Where(file => !Path.GetRelativePath(project, file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
                .SelectMany(file => File.ReadLines(file)
                    .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Regex.IsMatch(line, pattern))
                    .Select(_ => Path.GetFileName(file)))
                .ToList();
        }

        private static string TestFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
    }
}

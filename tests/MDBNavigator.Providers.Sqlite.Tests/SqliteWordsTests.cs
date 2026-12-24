using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // The editor's words (sqliteWords.ts in the UI) against the SQLite library this app has. When one fails after an update of
    // Microsoft.Data.Sqlite, add the new words to that file.
    public sealed class SqliteWordsTests : IDisposable
    {
        private static readonly string Source = File.ReadAllText(Path.Combine(
            TestFolder(), "..", "..", "mdb-navigator-ui", "src", "features", "databaseCommand", "completion", "sqlite", "sqliteWords.ts"));

        // Operators, the words of CURRENT_…, and what only SQLite itself or a test of it calls. load_extension is refused.
        private static readonly string[] NotOffered = [
            "->", "->>", "current_date", "current_time", "current_timestamp", "fts3_tokenizer", "glob", "like", "load_extension", "match", "matchinfo",
            "offsets", "optimize", "regexp", "rtreecheck", "rtreedepth", "rtreenode", "sqlite_compileoption_get", "sqlite_compileoption_used", "sqlite_log",
            "sqlite_source_id", "subtype"];

        private readonly SqliteTestFiles _files = new();
        private readonly SqliteConnection _connection;

        public SqliteWordsTests()
        {
            _files.Create("a.db", "create table a (x);");
            _connection = _files.Open().Open("a.db");
        }

        public void Dispose()
        {
            _connection.Dispose();
            _files.Dispose();
        }

        // The words between the backticks after the name.
        private static string[] Words(string name)
            => Regex.Match(Source, name + @"\b[^`]*`([^`]*)`").Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        private List<string> Read(string sql)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var values = new List<string>();
            while (reader.Read())
            {
                values.Add(reader.GetString(0));
            }
            return values;
        }

        [Fact]
        public void The_keywords_are_SQLites()
        {
            var keywords = Enumerable.Range(0, raw.sqlite3_keyword_count()).Select(i =>
            {
                Assert.Equal(raw.SQLITE_OK, raw.sqlite3_keyword_name(i, out var word));
                return word;
            });

            Assert.Equal(keywords.Concat(["TRUE", "FALSE"]).Order(StringComparer.Ordinal), Words("SQLITE_KEYWORDS").Order(StringComparer.Ordinal));
        }

        [Fact]
        public void The_functions_are_SQLites()
        {
            var functions = Read("select distinct name from pragma_function_list")
                .Where(name => !NotOffered.Contains(name) && !name.StartsWith("fts5", StringComparison.Ordinal) && !name.StartsWith("geopoly_", StringComparison.Ordinal));

            Assert.Equal(functions.Order(StringComparer.Ordinal), Words("SQLITE_FUNCTIONS").Select(word => word.ToLowerInvariant()).Order(StringComparer.Ordinal));
        }

        [Fact]
        public void The_table_functions_have_SQLites_columns()
        {
            var functions = Regex.Match(Source, @"const tableFunctions = `\s*([^`]*?)\s*`").Groups[1].Value.Split('\n', StringSplitOptions.TrimEntries).Select(line => line.Split(' ')).ToList();

            Assert.Equal(9, functions.Count);
            Assert.All(functions, function => Assert.Equal(Read($"select name from pragma_table_xinfo('{function[0]}') where hidden = 0"), function[1..]));
        }

        // Each keyword as a table, an alias and a column, without quotes. TRUE and FALSE work there and are 1 and 0 as a column; IF and WITH
        // fail in places not tried here.
        [Fact]
        public void The_reserved_words_are_the_ones_that_need_quotes()
        {
            var refused = Words("SQLITE_KEYWORDS").Where(word => !IsTaken($"with e as (select 1), {word}({word}) as (select 1) select {word}.{word}, {word} from {word} where {word} = 1 order by {word}")
                || !IsTaken($"select {word} from (select x as {word} from a) as {word}")
                || !IsTaken($"create temp table {word} ({word}, y{word})") || !IsTaken($"create temp table if not exists {word} ({word}, y{word})"));

            Assert.Equal(Words("SQLITE_RESERVED_WORDS").Except(["TRUE", "FALSE", "IF", "WITH"]).Order(StringComparer.Ordinal), refused.Except(["TRUE", "FALSE", "IF", "WITH"]).Order(StringComparer.Ordinal));
        }

        private bool IsTaken(string sql)
        {
            var result = raw.sqlite3_prepare_v2(_connection.Handle, sql, out var statement);
            statement?.Dispose();
            return result == raw.SQLITE_OK;
        }

        private static string TestFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
    }
}

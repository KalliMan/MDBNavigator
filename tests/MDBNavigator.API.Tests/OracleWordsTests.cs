using MDBNavigator.API.Tests.Infrastructure;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MDBNavigator.API.Tests
{
    // The editor's reserved words (oracleWords.ts in the UI) against real servers; mirrors SqliteWordsTests. When it fails with a newer
    // server, change that file.
    public abstract class OracleWordsTests
    {
        private readonly OracleServerFixture _fixture;

        protected OracleWordsTests(OracleServerFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task The_reserved_words_are_the_servers()
        {
            var source = File.ReadAllText(Path.Combine(TestFolder(), "..", "..", "mdb-navigator-ui", "src", "features", "databaseCommand", "completion", "oracle", "oracleWords.ts"));
            var words = Regex.Match(source, @"ORACLE_RESERVED_WORDS\b[^`]*`([^`]*)`").Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            // The others are signs.
            const string query = "select count(distinct keyword) from v$reserved_words where reserved = 'Y' and regexp_like(keyword, '^[A-Z]')";

            Assert.NotEmpty(words);
            Assert.Equal(words.Length, await _fixture.ScalarAsync($"{query} and keyword in ({string.Join(',', words.Select(word => $"'{word}'"))})"));
            Assert.Equal(words.Length, await _fixture.ScalarAsync(query));
        }

        private static string TestFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleWordsTestsOnFree : OracleWordsTests
    {
        public OracleWordsTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleWordsTestsOnXe : OracleWordsTests
    {
        public OracleWordsTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}

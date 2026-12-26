using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The editor's words (mongoWords.ts in the UI) against those the reader of commands and the hints know. When one fails, change the other list too.
    public class MongoWordsTests
    {
        private static readonly string Source = File.ReadAllText(Path.Combine(
            TestFolder(), "..", "..", "mdb-navigator-ui", "src", "features", "databaseCommand", "completion", "mongodb", "mongoWords.ts"));

        public static TheoryData<string, string[]> Lists => new()
        {
            { "MONGO_DATABASE_METHODS", [.. MongoCommandReader.DatabaseMethods] },
            { "MONGO_COLLECTION_METHODS", [.. MongoCommandReader.CollectionMethods] },
            { "MONGO_FIND_METHODS", [.. MongoCommandReader.FindMethods] },
            { "MONGO_AGGREGATE_METHODS", [.. MongoCommandReader.AggregateMethods] },
            { "MONGO_OPTIONS", [.. MongoOptions.Names] },
            { "MONGO_CONSTRUCTORS", [.. MongoConstructors.Names] },
            { "MONGO_JSON_KEYS", [.. MongoExtendedJson.Keys] },
            { "MONGO_STAGES", MongoOperators.Stages },
            { "MONGO_FIELD_CONDITIONS", MongoOperators.FieldConditions },
            { "MONGO_FILTER_CONDITIONS", MongoOperators.FilterConditions },
            { "MONGO_UPDATES", MongoOperators.Updates },
            { "MONGO_ACCUMULATORS", MongoOperators.Accumulators },
            { "MONGO_WINDOW_FUNCTIONS", MongoOperators.WindowFunctions },
            { "MONGO_EXPRESSIONS", MongoOperators.Expressions },
            { "MONGO_PARTS", MongoOperators.Parts }
        };

        [Theory]
        [MemberData(nameof(Lists))]
        public void The_editor_knows_the_same_words(string name, string[] known)
            => Assert.Equal(known.Order(StringComparer.Ordinal), Words(name).Order(StringComparer.Ordinal));

        // A new list in the UI has to be compared here too.
        [Fact]
        public void Every_list_of_the_editor_is_compared()
            => Assert.Equal(Lists.Select(list => (string)list[0]), Regex.Matches(Source, "export const (MONGO_[A-Z_]+)").Select(match => match.Groups[1].Value));

        // The words between the quotes after the name, single ones or backticks.
        private static string[] Words(string name)
            => Regex.Match(Source, name + @"\b = words\((['`])([^'`]*)\1\)").Groups[2].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        private static string TestFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
    }
}

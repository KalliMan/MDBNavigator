using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What the assistant hears about the commands, and what it says about an answer. A real model is never asked in a test.
    [Collection(FakeServerCollection.Name)]
    public class MongoCommandLanguageTests
    {
        private static MongoCommandLanguage Language(bool isReadOnly = false, bool isFerretDb = false) => new(isReadOnly, isFerretDb);

        [Fact]
        public void The_rules_name_everything_that_is_read()
        {
            var rules = Language().Rules;

            Assert.All(MongoCommandReader.DatabaseMethods.Concat(MongoCommandReader.CollectionMethods).Concat(MongoCommandReader.FindMethods).Concat(MongoCommandReader.AggregateMethods),
                method => Assert.Contains($"{method}(", rules));
            Assert.All(MongoOptions.Names, option => Assert.Contains(option.Split('.')[1], rules));
            Assert.Contains("createView(\"name\", \"source\", [stages])", rules);
            // Each word costs in every request.
            Assert.InRange(rules.Length, 1000, 5000);
        }

        // The rules must not teach what the reader refuses.
        [Theory]
        [InlineData("db.films.find({ \"address.city\": 1 })")]
        [InlineData("db.films.find(" + MongoCommandLanguage.LastWeek + ")")]
        [InlineData("db[\"my-films\"].find(); db.getCollection(\"my-films\").find()")]
        public void Their_examples_can_be_read(string script) => Assert.Null(Language().ProblemOf(script));

        [Fact]
        public void The_ways_to_write_a_value_can_be_read()
            => Assert.All(MongoConstructors.Usages, usage =>
            {
                Assert.Contains(usage, Language().Rules);
                Assert.Null(Language().ProblemOf($"db.films.find({{ a: {usage} }})"));
            });

        [Fact]
        public void The_usages_behind_find_can_be_read()
            => Assert.All(MongoCommandReader.FindUsages, usage => Assert.Null(Language().ProblemOf($"db.films.find().{usage}")));

        [Fact]
        public void What_a_server_or_a_connection_does_not_have_is_said_for_that_one_only()
        {
            Assert.DoesNotContain("FerretDB", Language().Rules);
            Assert.DoesNotContain("may only read", Language().Rules);
            Assert.Contains("FerretDB has no views", Language(isFerretDb: true).Rules);
            Assert.Contains("may only read", Language(isReadOnly: true).Rules);
        }

        [Theory]
        [InlineData("db.films.find({ year: 2006 }).sort({ title: 1 })", null)]
        [InlineData("// both\ndb.films.find()\ndb.people.aggregate([{ $match: {} }])", null)]
        [InlineData("db.films.drop()", null)]
        [InlineData("db.films.find().forEach(printjson)", "forEach takes a function, which isn't run here. The documents are in the result.")]
        [InlineData("db.films.find();\n\nconst since = new Date();\ndb.films.find({ created: since })", "Line 3: " + MongoMissing.NoShell)]
        [InlineData("\ndb.films.fnd()\n", "A collection has no method \"fnd\" here. Did you mean find?")]
        [InlineData("db.films.fnd()\n", "A collection has no method \"fnd\" here. Did you mean find?")]
        [InlineData("", MongoCommandLanguage.NoCommand)]
        [InlineData("// nothing", MongoCommandLanguage.NoCommand)]
        public void An_answer_that_can_not_be_read_has_a_problem(string script, string? problem) => Assert.Equal(problem, Language().ProblemOf(script));

        [Fact]
        public void So_has_one_that_would_be_refused_here()
        {
            Assert.Equal("This command changes something, and this connection may only read.", Language(isReadOnly: true).ProblemOf("db.films.drop()"));
            Assert.Equal("Line 2: $out and $merge write the result of a pipeline into a collection, and this connection may only read.",
                Language(isReadOnly: true).ProblemOf("db.films.find()\ndb.films.aggregate([{ $out: 'x' }])"));
            // Nothing was tried, so nothing "wasn't sent".
            Assert.Equal("FerretDB has no views. It would answer that all is well and make an ordinary, empty collection.", Language(isFerretDb: true).ProblemOf("db.createView('v', 'films', [])"));
            Assert.EndsWith("compares texts by their bytes.", Language(isFerretDb: true).ProblemOf("db.createCollection('c', { collation: { locale: 'en' } })"));
            Assert.Null(Language().ProblemOf("db.createView('v', 'films', [])"));
        }

        [Fact]
        public async Task A_connection_that_may_only_read_says_so()
        {
            await using var server = new FakeMongoServer();
            var provider = new MongoProvider();
            var settings = MongoServerTesting.Settings(server.Port);
            await using var client = await provider.ConnectAsync(settings with { IsReadOnly = true }, [System.Net.IPAddress.Loopback]).WaitAsync(MongoServerTesting.Limit);
            await using var other = await provider.ConnectAsync(settings, [System.Net.IPAddress.Loopback]).WaitAsync(MongoServerTesting.Limit);

            Assert.Equal((true, false), (client.IsReadOnly, other.IsReadOnly));
            Assert.Contains("may only read", client.Language!.Rules);
            Assert.DoesNotContain("may only read", other.Language!.Rules);
        }
    }
}

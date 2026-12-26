namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The command that lists what is in the way of a unique index. The API tests run it on both servers.
    public class MongoDuplicatesTests
    {
        private static string? CommandFor(string arguments, string collection = "db.films")
            => MongoDuplicates.Command(MongoScriptTesting.Command<MongoCreateIndex>($"{collection}.createIndex({arguments})"));

        [Theory]
        [InlineData("{ year: 1 }, { unique: true }", "db.films.aggregate([{ $group: { _id: \"$year\", count: { $sum: 1 } } }, { $match: { count: { $gt: 1 } } }])")]
        // Without $ifNull MongoDB would tell a missing field from null, which the index doesn't. A name in a document can't have a dot.
        [InlineData("{ 'address.city': 1, address_city: -1 }, { unique: true }",
            "db.films.aggregate([{ $group: { _id: { address_city: { $ifNull: [\"$address.city\", null] }, address_city_: { $ifNull: [\"$address_city\", null] } }, count: { $sum: 1 } } }, { $match: { count: { $gt: 1 } } }])")]
        // The documents that such an index leaves out.
        [InlineData("{ a: 1 }, { unique: true, sparse: true }", "db.films.aggregate([{ $match: { a: { $exists: true } } }, { $group: { _id: \"$a\", count: { $sum: 1 } } }, { $match: { count: { $gt: 1 } } }])")]
        [InlineData("{ a: 1 }, { unique: true, partialFilterExpression: { b: { $gt: 5 } } }",
            "db.films.aggregate([{ $match: { b: { $gt: 5 } } }, { $group: { _id: \"$a\", count: { $sum: 1 } } }, { $match: { count: { $gt: 1 } } }])")]
        // "a" and "A" are the same value for it.
        [InlineData("{ a: 1 }, { unique: true, collation: { locale: 'en', strength: 2 } }",
            "db.films.aggregate([{ $group: { _id: \"$a\", count: { $sum: 1 } } }, { $match: { count: { $gt: 1 } } }], { collation: { locale: \"en\", strength: 2 } })")]
        public void It_groups_by_the_keys_of_the_index(string arguments, string expected)
        {
            Assert.Equal(expected, CommandFor(arguments));
            // The user copies it into the editor.
            Assert.Null(MongoScript.Read(expected).Failure);
        }

        [Fact]
        public void Several_keys_of_a_sparse_index()
            => Assert.Contains("[{ $match: { $or: [{ a: { $exists: true } }, { b: { $exists: true } }] } }, { $group: ", CommandFor("{ a: 1, b: 1 }, { unique: true, sparse: true }"));

        [Fact]
        public void The_collection_is_written_as_a_command_needs_it()
            => Assert.StartsWith("db.getCollection(\"my-films\").aggregate(", CommandFor("{ a: 1 }", "db.getCollection('my-films')"));

        // A text or a place isn't grouped by its value, and nobody reads a hint of a page.
        [Fact]
        public void There_is_none_for_other_kinds_of_keys_and_none_too_long_to_read()
        {
            Assert.Null(CommandFor("{ title: 'text' }"));
            Assert.Null(CommandFor("{ '$**': 1 }"));
            Assert.Null(CommandFor("{ '" + new string('a', 2000) + "': 1 }"));
            Assert.Equal(MongoErrorHints.DuplicatesInTheWay, MongoDuplicates.Hint(MongoScriptTesting.Command<MongoCreateIndex>("db.films.createIndex({ title: 'text' })")));
        }
    }
}

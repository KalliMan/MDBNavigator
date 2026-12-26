using MDBNavigator.Providers.Abstractions.Schema;
using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The texts of the tree. The index documents are those MongoDB 8.0 and FerretDB 2.7 send to listIndexes.
    public class MongoTextTests
    {
        [Theory]
        [InlineData("{ v: 2, key: { _id: 1 }, name: '_id_' }", IndexType.PrimaryKey, "_id: 1")]
        [InlineData("{ v: 2, key: { title: 1 }, name: 'x', unique: true }", IndexType.Unique, "title: 1")]
        [InlineData("{ v: 2, key: { year: -1, title: 1 }, name: 'x', sparse: true }", IndexType.Regular, "year: -1, title: 1 (sparse: true)")]
        [InlineData("{ v: 2, key: { seen: 1 }, name: 'x', expireAfterSeconds: 3600 }", IndexType.Regular, "seen: 1 (expireAfterSeconds: 3600)")]
        [InlineData("{ v: 2, key: { loc: '2dsphere' }, name: 'x', '2dsphereIndexVersion': 3 }", IndexType.Regular, "loc: 2dsphere")]
        [InlineData("{ v: 2, key: { a: 1 }, name: 'x', partialFilterExpression: { year: { $gt: 2000 } } }", IndexType.Regular,
            "a: 1 (partialFilterExpression: { \"year\" : { \"$gt\" : 2000 } })")]
        // The key of a text index is the server's own; its fields are in "weights".
        [InlineData("{ v: 2, key: { _fts: 'text', _ftsx: 1 }, name: 'x', weights: { plot: 1, title: 5 }, default_language: 'english', textIndexVersion: 3 }",
            IndexType.Regular, "plot: text, title: text (default_language: english)")]
        public void An_index_shows_its_keys_and_options(string index, IndexType type, string detail)
        {
            var result = MongoText.Index(BsonDocument.Parse(index));

            Assert.Equal(type, result.IndexType);
            Assert.Equal(type != IndexType.Regular, result.IsUnique);
            Assert.Equal(detail, result.Detail);
        }

        [Fact]
        public void A_stage_is_one_line_of_JSON()
            => Assert.Equal(["{ \"$match\" : { \"year\" : { \"$gt\" : 1980 } } }", "{ \"$project\" : { \"title\" : 1 } }"],
                MongoText.Stages(BsonDocument.Parse("{ p: [{ $match: { year: { $gt: 1980 } } }, { $project: { title: 1 } }] }")["p"].AsBsonArray));

        [Fact]
        public void Long_stages_and_long_pipelines_are_cut()
        {
            var stages = MongoText.Stages(new BsonArray(Enumerable.Range(0, MongoText.MaxStages + 3).Select(_ => new BsonDocument("$match", new string('x', 2000)))));

            Assert.Equal(MongoText.MaxStages + 1, stages.Count);
            Assert.Equal(MongoText.MaxLength + 1, stages[0].Length);
            Assert.EndsWith("…", stages[0]);
            Assert.Equal("… and 3 more", stages[^1]);
        }

        // The driver's writer stops at a hundred levels with an exception; the server keeps more, and one such view must not hide the others.
        [Fact]
        public void What_is_nested_too_deeply_has_a_mark_and_does_not_hide_the_rest()
        {
            var deep = Enumerable.Range(0, 150).Aggregate(new BsonDocument("a", 1), (inner, _) => new BsonDocument("a", inner));

            Assert.Equal(["(nested too deeply to show)", "{ \"$limit\" : 5 }"], MongoText.Stages([deep, new BsonDocument("$limit", 5)]));
            Assert.Equal("a: 1 (partialFilterExpression: (nested too deeply to show))",
                MongoText.Index(new BsonDocument { { "name", "x" }, { "key", new BsonDocument("a", 1) }, { "partialFilterExpression", deep } }).Detail);
        }
    }
}

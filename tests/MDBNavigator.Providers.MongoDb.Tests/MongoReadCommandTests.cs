using MongoDB.Bson;
using static MDBNavigator.Providers.MongoDb.Tests.MongoScriptTesting;
using Kind = MDBNavigator.Providers.MongoDb.MongoReadCommand.Kind;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What the server is asked for each command. That the servers understand it is the API tests' part.
    public class MongoReadCommandTests
    {
        private static MongoReadCommand Read(string text, int batchSize = 500, int? maxRows = 100_000) => MongoReadCommand.From(Command(text), batchSize, maxRows);

        [Theory]
        [InlineData("db.films.find()", "{ find: 'films', filter: {}, limit: 100001, batchSize: 500 }")]
        [InlineData("db.films.find({ year: 1979 }, { title: 1 }).sort({ title: 1 }).skip(5).limit(10).hint('title_1').collation({ locale: 'en' })",
            "{ find: 'films', filter: { year: 1979 }, projection: { title: 1 }, sort: { title: 1 }, skip: 5, limit: 10, hint: 'title_1', collation: { locale: 'en' }, batchSize: 500 }")]
        [InlineData("db.films.find().limit(500000)", "{ find: 'films', filter: {}, limit: 100001, batchSize: 500 }")]
        [InlineData("db.films.findOne({ year: 1979 })", "{ find: 'films', filter: { year: 1979 }, limit: 1, batchSize: 500 }")]
        [InlineData("db.films.aggregate([{ $match: { year: 1979 } }], { allowDiskUse: true, maxTimeMS: 5 })",
            "{ aggregate: 'films', pipeline: [{ $match: { year: 1979 } }], cursor: { batchSize: 500 }, allowDiskUse: true }")]
        [InlineData("db.getCollectionInfos()", "{ listCollections: 1 }")]
        [InlineData("db.films.getIndexes()", "{ listIndexes: 'films' }")]
        public void Documents_come_in_batches_and_one_more_than_the_app_shows(string text, string expected)
        {
            var read = Read(text);

            Assert.Equal(BsonDocument.Parse(expected), read.Command);
            Assert.Equal(Kind.Documents, read.Answer);
        }

        [Fact]
        public void A_small_row_limit_makes_the_first_batch_small()
        {
            Assert.Equal(BsonDocument.Parse("{ find: 'films', filter: {}, limit: 11, batchSize: 11 }"), Read("db.films.find()", maxRows: 10).Command);
            Assert.Equal(11, Read("db.films.aggregate([])", maxRows: 10).Command["cursor"]["batchSize"]);
        }

        [Fact]
        public void Without_a_row_limit_nothing_is_added()
            => Assert.Equal(BsonDocument.Parse("{ find: 'films', filter: {}, batchSize: 500 }"), Read("db.films.find()", maxRows: null).Command);

        [Theory]
        [InlineData("db.films.countDocuments({ year: 1979 })",
            "{ aggregate: 'films', pipeline: [{ $match: { year: 1979 } }, { $group: { _id: 1, n: { $sum: 1 } } }], cursor: {} }")]
        [InlineData("db.films.find({ year: 1979 }).skip(1).limit(5).hint('year_1').count()",
            "{ aggregate: 'films', pipeline: [{ $match: { year: 1979 } }, { $skip: 1 }, { $limit: 5 }, { $group: { _id: 1, n: { $sum: 1 } } }], cursor: {}, hint: 'year_1' }")]
        public void Counting_is_a_pipeline(string text, string expected)
        {
            var read = Read(text);

            Assert.Equal(BsonDocument.Parse(expected), read.Command);
            Assert.Equal(Kind.CountedDocuments, read.Answer);
        }

        [Theory]
        [InlineData("db.films.estimatedDocumentCount()", "{ count: 'films' }", Kind.Count)]
        [InlineData("db.films.distinct('studio.name', { year: 1979 })", "{ distinct: 'films', key: 'studio.name', query: { year: 1979 } }", Kind.Values)]
        [InlineData("db.getCollectionNames()", "{ listCollections: 1, nameOnly: true, authorizedCollections: true }", Kind.CollectionNames)]
        [InlineData("db.stats()", "{ dbStats: 1 }", Kind.Whole)]
        public void The_others_answer_at_once(string text, string expected, object kind)
        {
            var read = Read(text);

            Assert.Equal(BsonDocument.Parse(expected), read.Command);
            Assert.Equal(kind, read.Answer);
        }

        [Theory]
        [InlineData("db.films.find({ year: 1979 }).limit(5).maxTimeMS(7).explain()", "{ explain: { find: 'films', filter: { year: 1979 }, limit: 5 }, verbosity: 'queryPlanner' }")]
        [InlineData("db.films.aggregate([], { maxTimeMS: 7 }).explain('executionStats')", "{ explain: { aggregate: 'films', pipeline: [], cursor: {} }, verbosity: 'executionStats' }")]
        public void A_plan_is_of_the_users_own_command_without_the_apps_limits(string text, string expected)
        {
            var read = Read(text);

            Assert.Equal(BsonDocument.Parse(expected), read.Command);
            Assert.Equal((Kind.Whole, 7), (read.Answer, read.MaxTimeMs));
        }

        [Theory]
        [InlineData("db.films.find()", null, false)]
        [InlineData("db.films.find().maxTimeMS(9).collation({ locale: 'en' })", 9, true)]
        [InlineData("db.films.aggregate([], { maxTimeMS: 9, collation: { locale: 'en' } })", 9, true)]
        [InlineData("db.films.find({ a: 1 }).maxTimeMS(9).collation({ locale: 'en' }).count()", 9, true)]
        public void The_users_time_and_collation_are_known(string text, int? maxTimeMs, bool usesCollation)
        {
            var read = Read(text);

            Assert.Equal((maxTimeMs, usesCollation), (read.MaxTimeMs, read.UsesCollation));
            Assert.False(read.Command.Contains("maxTimeMS"));
        }
    }
}

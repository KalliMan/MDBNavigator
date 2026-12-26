using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What ends before a server is asked. The rest is in the API tests.
    public class MongoQueryRunnerTests
    {
        // There is no database, so a test fails when anything is sent; and no writer, so this connection may only read.
        private readonly MongoQueryRunner _runner = new(null!, null, new MongoServerInfo(IsFerretDb: false, new Version(8, 0)), TimeProvider.System);

        private async Task<(List<QueryStreamItem> Items, Exception? Error)> Run(string script)
        {
            var items = new List<QueryStreamItem>();
            var error = await Record.ExceptionAsync(async () =>
            {
                await foreach (var item in _runner.StreamQuery(script, batchSize: 500))
                {
                    items.Add(item);
                }
            });
            return (items, error);
        }

        [Fact]
        public async Task A_mistake_in_a_later_statement_is_found_before_the_first_one_runs()
        {
            var (items, error) = await Run("db.films.find();\ndb.films.fnd()");

            var started = Assert.IsType<StatementStarted>(Assert.Single(items));
            Assert.Equal((1, 2, 2), (started.StatementIndex, started.StatementCount, started.Line));
            Assert.Equal("db.films.find();\ndb.films.".Length, Assert.IsType<MongoScriptException>(error).Offset);
        }

        [Theory]
        [InlineData("db.films.insertOne({ a: 1 })", MongoQueryRunner.OnlyReading)]
        [InlineData("db.films.aggregate([{ $out: 'copy' }])", MongoQueryRunner.OnlyReadingPipeline)]
        [InlineData("db.films.aggregate([{ $merge: 'copy' }]).explain()", MongoQueryRunner.OnlyReadingPipeline)]
        [InlineData("db.films.drop()", MongoQueryRunner.OnlyReading)]
        [InlineData("db.createCollection('new')", MongoQueryRunner.OnlyReading)]
        public async Task A_connection_that_may_only_read_refuses_a_write_before_anything_runs(string command, string message)
        {
            var (items, error) = await Run("db.films.find();\n" + command);

            var started = Assert.IsType<StatementStarted>(Assert.Single(items));
            Assert.Equal(1, started.StatementIndex);
            var refusal = Assert.IsType<MongoScriptException>(error);
            // Counted against a guest of the demo.
            Assert.Equal((message, 17, true), (refusal.Message, refusal.Offset, refusal.IsRefusal));
        }

        [Theory]
        [InlineData("")]
        [InlineData("// nothing")]
        public async Task A_text_without_a_command_does_nothing(string script)
        {
            var (items, error) = await Run(script);

            Assert.Empty(items);
            Assert.Null(error);
        }

        [Fact]
        public void A_plan_comes_from_explain() => Assert.Throws<FeatureNotAvailableException>(() => _runner.StreamPlan("db.films.find()", analyze: false));
    }
}

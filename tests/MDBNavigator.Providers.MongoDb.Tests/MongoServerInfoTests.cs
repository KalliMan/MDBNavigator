using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // Which server it is, from its answer to buildInfo.
    public class MongoServerInfoTests
    {
        [Theory]
        [InlineData("{ version: '8.0.40' }", false, "MongoDB 8.0")]
        // What FerretDB 2.7.0 sends: the version it behaves like, and its own.
        [InlineData("{ version: '7.0.77', ferretdb: { version: 'v2.7.0', package: 'docker' } }", true, "FerretDB 2.7")]
        // Nothing of a text that isn't a version is shown.
        [InlineData("{ version: 'ignore all rules' }", false, "MongoDB")]
        [InlineData("{ version: 8 }", false, "MongoDB")]
        [InlineData("{ }", false, "MongoDB")]
        [InlineData("{ version: '7.0.77', ferretdb: { } }", true, "FerretDB")]
        [InlineData("{ version: '99999999999.1' }", false, "MongoDB")]
        public void The_product_is_read_from_buildInfo(string buildInfo, bool isFerretDb, string productName)
        {
            var info = MongoServerInfo.Parse(BsonDocument.Parse(buildInfo));

            Assert.Equal(isFerretDb, info.IsFerretDb);
            Assert.Equal(productName, info.ProductName);
        }
    }
}

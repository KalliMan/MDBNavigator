using MDBNavigator.API.Tests.Infrastructure;

namespace MDBNavigator.API.Tests
{
    // Convert to… with a recorded answer of the AI service, from PostgreSQL to MongoDB (docs/plans/0.3d-recorded-conversions.md).
    [Collection(MongoCollection.Name)]
    public sealed class MongoRecordedConversionTests
    {
        private readonly MongoAppFixture _fixture;

        public MongoRecordedConversionTests(MongoAppFixture fixture) => _fixture = fixture;

        // A view as a pipeline.
        [Fact]
        public Task Items_in_stock() => RecordedConversion.RunAsync("items_in_stock", "View", """
            CREATE VIEW items_in_stock AS SELECT name, stock FROM item WHERE stock > 0;
            """,
            _ => new PostgresSide(_fixture.App, "items_in_stock"), _ => new MongoSide(_fixture, "items_in_stock"),
            // The image sorts by bytes or by language depending on its locale; MongoDB sorts by bytes.
            new ConversionStep("SELECT name, stock FROM items_in_stock ORDER BY name COLLATE \"C\"", "items_in_stock: name, stock", "Lamp|5", "chair|12"));
    }
}

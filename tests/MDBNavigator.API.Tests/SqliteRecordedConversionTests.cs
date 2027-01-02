using MDBNavigator.API.Tests.Infrastructure;

namespace MDBNavigator.API.Tests
{
    // Convert to… with a recorded answer of the AI service, from PostgreSQL to a SQLite file (docs/plans/0.3d-recorded-conversions.md).
    public sealed class SqliteRecordedConversionTests : IClassFixture<AppFixture>
    {
        private readonly AppFixture _postgres;

        public SqliteRecordedConversionTests(AppFixture postgres) => _postgres = postgres;

        // A date that is text.
        [Fact]
        public Task Item_years() => RecordedConversion.RunAsync("item_years", "View", """
            CREATE VIEW item_years AS
            SELECT i.id, i.name, extract(year FROM i.added)::int AS added_year, count(s.id) AS sales
            FROM item i LEFT JOIN sale s ON s.item_id = i.id GROUP BY i.id, i.name, i.added;
            """,
            _ => new PostgresSide(_postgres, "item_years"), app => new SqliteSide(app),
            ConversionStep.Same("SELECT id, name, added_year, sales FROM item_years ORDER BY id", "1|Lamp|2026|2", "2|Desk|2026|0", "3|chair|2025|2"));
    }
}

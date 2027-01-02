using MDBNavigator.API.Tests.Infrastructure;

namespace MDBNavigator.API.Tests
{
    // Convert to… with a recorded answer of the AI service, between MariaDB and PostgreSQL (docs/plans/0.3d-recorded-conversions.md).
    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlRecordedConversionTests
    {
        private readonly MariaDbAppFixture _fixture;

        public MySqlRecordedConversionTests(MariaDbAppFixture fixture) => _fixture = fixture;

        private ConversionSide MariaDb(string name) => new MySqlSide(_fixture.Host, _fixture.Port, name);

        private ConversionSide Postgres(string name) => new PostgresSide(_fixture.App, name);

        // The order of DECLARE, a loop, SIGNAL.
        [Fact]
        public Task Restock() => RecordedConversion.RunAsync("restock", "Procedure", """
            CREATE PROCEDURE restock(p_low int, p_add int) LANGUAGE plpgsql AS $$
            DECLARE
                r record;
            BEGIN
                IF p_add <= 0 THEN
                    RAISE EXCEPTION 'Cannot add % pieces', p_add;
                END IF;
                FOR r IN SELECT id FROM item WHERE stock < p_low ORDER BY id LOOP
                    UPDATE item SET stock = stock + p_add WHERE id = r.id;
                END LOOP;
            END;
            $$;
            """,
            _ => Postgres("restock"), _ => MariaDb("restock"),
            ConversionStep.Same("CALL restock(6, 10)"),
            ConversionStep.Same("SELECT id, stock FROM item ORDER BY id", "1|15", "2|10", "3|12"),
            ConversionStep.Same("CALL restock(6, 0)", "error: Cannot add 0 pieces"));

        // Dates, DATEDIFF.
        [Fact]
        public Task Sales_per_day() => RecordedConversion.RunAsync("sales_per_day", "View", """
            CREATE VIEW sales_per_day AS SELECT DATE(s.sold_at) AS sold_on, SUM(s.quantity) AS pieces, DATEDIFF(MAX(s.sold_at), MIN(i.added)) AS days_after FROM sale s JOIN item i ON i.id = s.item_id GROUP BY DATE(s.sold_at)
            """,
            _ => MariaDb("sales_per_day"), _ => Postgres("sales_per_day"),
            ConversionStep.Same("SELECT sold_on, pieces, days_after FROM sales_per_day ORDER BY sold_on", "2026-03-01|3|50", "2026-03-02|4|61", "2026-03-05|1|64"));
    }
}

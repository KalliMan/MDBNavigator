using MDBNavigator.API.Tests.Infrastructure;

namespace MDBNavigator.API.Tests
{
    // Convert to… with a recorded answer of the AI service, with Oracle Free on one side (docs/plans/0.3d-recorded-conversions.md). Two classes, so that
    // only one server runs beside it at a time, as in the copy tests. No "MySql" in a method's name: the part of the tests with it in their names would
    // start an Oracle server too.
    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleRecordedConversionTests : IClassFixture<NeighbourMySql>
    {
        private readonly OracleFreeAppFixture _fixture;
        private readonly NeighbourMySql _neighbour;

        public OracleRecordedConversionTests(OracleFreeAppFixture fixture, NeighbourMySql neighbour)
        {
            _fixture = fixture;
            _neighbour = neighbour;
        }

        private ConversionSide Oracle(string name) => new OracleSide(_fixture, name);

        private ConversionSide Postgres(string name) => new PostgresSide(_fixture.App, name);

        private ConversionSide Neighbour(string name) => new MySqlSide(_neighbour.Server.Host, _neighbour.Server.Port, name);

        // || with NULL, NO_DATA_FOUND.
        [Fact]
        public Task Item_label() => RecordedConversion.RunAsync("item_label", "Function", """
            CREATE FUNCTION item_label(p_id NUMBER, p_note VARCHAR2) RETURN VARCHAR2 IS
              v_name item.name%TYPE;
            BEGIN
              SELECT name INTO v_name FROM item WHERE id = p_id;
              -- Without a note it is the name alone.
              RETURN v_name || p_note;
            EXCEPTION
              WHEN NO_DATA_FOUND THEN
                RETURN 'no item ' || p_id;
            END;
            """,
            _ => Oracle("item_label"), _ => Postgres("item_label"),
            new ConversionStep("SELECT item_label(1, NULL), item_label(1, ' (new)'), item_label(99, NULL) FROM dual",
                "SELECT item_label(1, NULL), item_label(1, ' (new)'), item_label(99, NULL)", "Lamp|Lamp (new)|no item 99"));

        // WITH, SELECT INTO, an error.
        [Fact]
        public Task Revenue_of() => RecordedConversion.RunAsync("revenue_of", "Function", """
            CREATE FUNCTION revenue_of(p_item int) RETURNS numeric LANGUAGE plpgsql STABLE AS $$
            DECLARE
                total numeric;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM item WHERE id = p_item) THEN
                    RAISE EXCEPTION 'No item % here', p_item;
                END IF;
                WITH sold AS (SELECT sum(quantity) AS pieces FROM sale WHERE item_id = p_item)
                SELECT coalesce(sold.pieces, 0) * item.price INTO total FROM item CROSS JOIN sold WHERE item.id = p_item;
                RETURN total;
            END;
            $$;
            """,
            _ => Postgres("revenue_of"), _ => Oracle("revenue_of"),
            new ConversionStep("SELECT revenue_of(1), revenue_of(2), revenue_of(3)", "SELECT revenue_of(1), revenue_of(2), revenue_of(3) FROM dual", "59.7|0|227.5"),
            new ConversionStep("SELECT revenue_of(99)", "SELECT revenue_of(99) FROM dual", "error: No item 99 here"));

        // RAISE_APPLICATION_ERROR with a joined text.
        [Fact]
        public Task Set_price() => RecordedConversion.RunAsync("set_price", "Procedure", """
            CREATE PROCEDURE set_price(p_id NUMBER, p_price NUMBER) IS
              v_old item.price%TYPE;
            BEGIN
              SELECT price INTO v_old FROM item WHERE id = p_id;
              IF p_price > v_old * 2 THEN
                RAISE_APPLICATION_ERROR(-20001, 'Too much for item ' || p_id || ': ' || p_price);
              END IF;
              UPDATE item SET price = ROUND(p_price, 2) WHERE id = p_id;
            END;
            """,
            _ => Oracle("set_price"), _ => Neighbour("set_price"),
            new ConversionStep("BEGIN set_price(1, 25); END;", "CALL set_price(1, 25)"),
            ConversionStep.Same("SELECT price FROM item WHERE id = 1", "25"),
            new ConversionStep("BEGIN set_price(1, 90); END;", "CALL set_price(1, 90)", "error: Too much for item 1: 90"),
            ConversionStep.Same("SELECT price FROM item WHERE id = 1", "25"));
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleRecordedConversionTestsWithSqlServer : IClassFixture<NeighbourSqlServer>
    {
        private readonly OracleFreeAppFixture _fixture;
        private readonly NeighbourSqlServer _neighbour;

        public OracleRecordedConversionTestsWithSqlServer(OracleFreeAppFixture fixture, NeighbourSqlServer neighbour)
        {
            _fixture = fixture;
            _neighbour = neighbour;
        }

        // TOP with an order, + for texts, a date without its time.
        [Fact]
        public Task Recent_sales() => RecordedConversion.RunAsync("recent_sales", "View", """
            CREATE VIEW dbo.recent_sales AS
            SELECT TOP (2) s.id, i.name + N' x ' + CONVERT(nvarchar(10), s.quantity) AS what, CONVERT(date, s.sold_at) AS sold_on, ISNULL(s.buyer, N'unknown') AS buyer
            FROM dbo.sale s JOIN dbo.item i ON i.id = s.item_id ORDER BY s.sold_at DESC;
            """,
            _ => new SqlServerSide(_neighbour.Host, _neighbour.Port, "recent_sales"), _ => new OracleSide(_fixture, "recent_sales"),
            ConversionStep.Same("SELECT id, what, sold_on, buyer FROM recent_sales ORDER BY id", "3|chair x 4|2026-03-02|Ann", "4|chair x 1|2026-03-05|unknown"));
    }
}

using MDBNavigator.API.Tests.Infrastructure;

namespace MDBNavigator.API.Tests
{
    // Convert to… with a recorded answer of the AI service, with SQL Server on one side: the original and the converted object give the same
    // (docs/plans/0.3d-recorded-conversions.md). The MySQL server beside it is for the conversions to and from it.
    [Collection(SqlServerCollection.Name)]
    public sealed class SqlServerRecordedConversionTests : IClassFixture<NeighbourMySql>
    {
        private readonly SqlServerAppFixture _fixture;
        private readonly NeighbourMySql _neighbour;

        public SqlServerRecordedConversionTests(SqlServerAppFixture fixture, NeighbourMySql neighbour)
        {
            _fixture = fixture;
            _neighbour = neighbour;
        }

        private ConversionSide SqlServer(string name) => new SqlServerSide(_fixture.Host, _fixture.Port, name);

        private ConversionSide Postgres(string name) => new PostgresSide(_fixture.App, name);

        private ConversionSide Neighbour(string name) => new MySqlSide(_neighbour.Server.Host, _neighbour.Server.Port, name);

        // An error with a joined text, a parameter named as a column.
        [Fact]
        public Task Sell_item() => RecordedConversion.RunAsync("sell_item", "Procedure", """
            CREATE PROCEDURE dbo.sell_item @item_id int, @quantity int, @buyer nvarchar(30) AS
            BEGIN
                SET NOCOUNT ON;
                DECLARE @stock int;
                SELECT @stock = stock FROM dbo.item WHERE id = @item_id;
                IF @stock < @quantity
                BEGIN
                    DECLARE @message nvarchar(200) = CONCAT(N'Only ', @stock, N' left of item ', @item_id);
                    THROW 50001, @message, 1;
                END;
                UPDATE dbo.item SET stock = stock - @quantity WHERE id = @item_id;
                INSERT INTO dbo.sale (id, item_id, quantity, sold_at, buyer)
                SELECT MAX(id) + 1, @item_id, @quantity, SYSDATETIME(), @buyer FROM dbo.sale;
            END;
            """,
            _ => SqlServer("sell_item"), _ => Postgres("sell_item"),
            new ConversionStep("EXEC dbo.sell_item 1, 2, N'Cid'", "CALL sell_item(1, 2, 'Cid')"),
            ConversionStep.Same("SELECT id, stock FROM item ORDER BY id", "1|3", "2|0", "3|12"),
            ConversionStep.Same("SELECT id, item_id, quantity, buyer FROM sale WHERE id > 4", "5|1|2|Cid"),
            new ConversionStep("EXEC dbo.sell_item 1, 4, N'Cid'", "CALL sell_item(1, 4, 'Cid')", "error: Only 3 left of item 1"),
            ConversionStep.Same("SELECT stock FROM item WHERE id = 1", "3"));

        // STRING_AGG has no DISTINCT.
        [Fact]
        public Task Item_buyers() => RecordedConversion.RunAsync("item_buyers", "View", """
            CREATE VIEW item_buyers AS SELECT i.id, i.name, GROUP_CONCAT(DISTINCT s.buyer ORDER BY s.buyer SEPARATOR ', ') AS buyers, COUNT(*) AS sales FROM item i JOIN sale s ON s.item_id = i.id GROUP BY i.id, i.name
            """,
            _ => Neighbour("item_buyers"), _ => SqlServer("item_buyers"),
            ConversionStep.Same("SELECT id, name, buyers, sales FROM item_buyers ORDER BY id", "1|Lamp|Ann, Bob|2", "3|chair|Ann|2"));

        // A function that returns rows, ILIKE.
        [Fact]
        public Task Items_named() => RecordedConversion.RunAsync("items_named", "Function", """
            CREATE FUNCTION items_named(part text) RETURNS TABLE (id int, name text) LANGUAGE sql STABLE AS $$
                -- Upper and lower case don't matter.
                SELECT i.id, i.name::text FROM item i WHERE i.name ILIKE '%' || part || '%' ORDER BY i.id;
            $$;
            """,
            _ => Postgres("items_named"), _ => SqlServer("items_named"),
            new ConversionStep("SELECT id, name FROM items_named('CH') ORDER BY id", "SELECT id, name FROM dbo.items_named(N'CH') ORDER BY id", "3|chair"),
            new ConversionStep("SELECT id, name FROM items_named('zzz') ORDER BY id", "SELECT id, name FROM dbo.items_named(N'zzz') ORDER BY id"));

        // An UNSIGNED number below zero.
        [Fact]
        public Task Stock_after() => RecordedConversion.RunAsync("stock_after", "Function", """
            CREATE FUNCTION dbo.stock_after(@item_id int, @quantity int) RETURNS int AS
            BEGIN
                DECLARE @left int;
                -- Below zero: that many have to be ordered.
                SELECT @left = stock - @quantity FROM dbo.item WHERE id = @item_id;
                RETURN @left;
            END;
            """,
            _ => SqlServer("stock_after"), _ => Neighbour("stock_after"),
            new ConversionStep("SELECT dbo.stock_after(1, 7), dbo.stock_after(1, 2)", "SELECT stock_after(1, 7), stock_after(1, 2)", "-2|3"));
    }
}

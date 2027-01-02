using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleTableEditorTests
    {
        private static OracleEditTable Table(params OracleEditKeyRow[] key) => new("Shop", "ITEMS", new OracleEditTableRow { Temporary = "N", External = "NO" },
            [new OracleColumnRow { ColumnName = "ID", DataType = "NUMBER" }, new OracleColumnRow { ColumnName = "Order", DataType = "NUMBER" }, new OracleColumnRow { ColumnName = "J", DataType = "JSON" }], key, "AL32UTF8");

        // A comment at the end of the filter can't hide the bracket.
        [Fact]
        public void The_rows_come_in_the_keys_order_and_the_filter_stands_on_its_own_lines()
        {
            var table = Table(new OracleEditKeyRow { Name = "Order", Position = 1, Status = "ENABLED" }, new OracleEditKeyRow { Name = "ID", Position = 2, Status = "ENABLED" });

            Assert.Equal("SELECT /*+ FIRST_ROWS(1001) */ ID, \"Order\", JSON_SERIALIZE(J RETURNING CLOB), ROWID\nFROM \"Shop\".ITEMS\nWHERE (\nid = 1 -- x\n)\nORDER BY \"Order\", ID", OracleTableEditor.SelectSql(table, "id = 1 -- x", 1000));
            Assert.Equal("SELECT /*+ FIRST_ROWS(11) */ ID, \"Order\", JSON_SERIALIZE(J RETURNING CLOB)\nFROM \"Shop\".ITEMS", OracleTableEditor.SelectSql(Table(), null, 10));
        }

        [Fact]
        public void What_became_of_the_changes_is_told()
        {
            var unknown = OracleTableEditor.Failure(null, new OracleGuardedTransaction.NotConfirmedException(), isLocking: false);
            Assert.Equal((null, OracleTableEditor.NotConfirmed, true), (unknown.ChangeIndex, unknown.Message, unknown.MayBeSaved));

            var late = OracleTableEditor.Failure(2, new TimeoutException("x"), isLocking: false);
            Assert.Equal((2, OracleTableEditor.TookTooLong, false), (late.ChangeIndex, late.Message, late.MayBeSaved));
            Assert.Null(late.InnerException);

            var other = OracleTableEditor.Failure(1, new InvalidOperationException("The connection is gone."), isLocking: true);
            Assert.Equal((1, "The connection is gone.", false), (other.ChangeIndex, other.Message, other.MayBeSaved));
        }

        [Fact]
        public void The_texts_name_the_limits()
        {
            Assert.Contains("within 5 seconds", OracleTableEditor.Locked);
            Assert.Contains("longer than 45 seconds", OracleTableEditor.TookTooLong);
            Assert.Contains("longer than 45 seconds", OracleTableEditor.LoadTookTooLong);
        }
    }
}

using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // What a column's and a table's rows of the catalog mean for Edit Data.
    public class OracleEditColumnTests
    {
        private static OracleEditColumn Column(string dataType, string? owner = null, string nullable = "Y", string? isVirtual = "NO", string? identity = null, int? defaultLength = null)
            => new(new OracleColumnRow { ColumnName = "C", DataType = dataType, TypeOwner = owner, Nullable = nullable, IsVirtual = isVirtual, IdentityType = identity, DefaultLength = defaultLength }, null);

        [Theory]
        [InlineData("NUMBER", nameof(OracleEditKind.Number))]
        [InlineData("FLOAT", nameof(OracleEditKind.Number))]
        [InlineData("BINARY_FLOAT", nameof(OracleEditKind.BinaryFloat))]
        [InlineData("BINARY_DOUBLE", nameof(OracleEditKind.BinaryDouble))]
        [InlineData("BOOLEAN", nameof(OracleEditKind.Boolean))]
        [InlineData("DATE", nameof(OracleEditKind.Date))]
        [InlineData("TIMESTAMP(6)", nameof(OracleEditKind.Timestamp))]
        [InlineData("TIMESTAMP(3) WITH TIME ZONE", nameof(OracleEditKind.TimestampTz))]
        [InlineData("TIMESTAMP(3) WITH LOCAL TIME ZONE", nameof(OracleEditKind.TimestampLtz))]
        [InlineData("INTERVAL DAY(2) TO SECOND(6)", nameof(OracleEditKind.DayInterval))]
        [InlineData("INTERVAL YEAR(2) TO MONTH", nameof(OracleEditKind.YearInterval))]
        [InlineData("CHAR", nameof(OracleEditKind.Text))]
        [InlineData("NVARCHAR2", nameof(OracleEditKind.Text))]
        [InlineData("NCLOB", nameof(OracleEditKind.LargeText))]
        [InlineData("JSON", nameof(OracleEditKind.Json))]
        [InlineData("RAW", nameof(OracleEditKind.Raw))]
        [InlineData("BLOB", nameof(OracleEditKind.LargeBinary))]
        [InlineData("LONG RAW", nameof(OracleEditKind.LargeBinary))]
        [InlineData("LONG", nameof(OracleEditKind.Other))]
        [InlineData("BFILE", nameof(OracleEditKind.Other))]
        [InlineData("ROWID", nameof(OracleEditKind.Other))]
        [InlineData("VECTOR", nameof(OracleEditKind.Other))]
        public void Each_type_has_its_kind(string dataType, string kind) => Assert.Equal(kind, OracleEditColumn.KindOf(dataType, null).ToString());

        [Fact]
        public void A_type_of_somebodys_is_never_taken_for_a_built_in_one() => Assert.Equal(OracleEditKind.Other, OracleEditColumn.KindOf("DATE", "SCOTT"));

        [Fact]
        public void Only_what_can_be_written_is_editable()
        {
            Assert.Null(Column("NUMBER").Column.ReadOnly);
            Assert.Null(Column("NUMBER", identity: "BY DEFAULT").Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Identity, Column("NUMBER", identity: "ALWAYS").Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Generated, Column("NUMBER", isVirtual: "YES", defaultLength: 6).Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Binary, Column("RAW").Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Binary, Column("BLOB").Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Unsupported, Column("LONG").Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Unsupported, Column("XMLTYPE", "PUBLIC").Column.ReadOnly);
            // As the catalog has such a column.
            Assert.Equal(ColumnReadOnlyReason.Unsupported, Column("XMLTYPE", "PUBLIC", isVirtual: "YES").Column.ReadOnly);
            Assert.False(Column("XMLTYPE", "PUBLIC", isVirtual: "YES").Column.HasDefault);
        }

        [Fact]
        public void What_fills_a_column_by_itself_is_a_default()
        {
            Assert.False(Column("NUMBER").Column.HasDefault);
            Assert.True(Column("NUMBER", defaultLength: 1).Column.HasDefault);
            Assert.True(Column("NUMBER", identity: "BY DEFAULT").Column.HasDefault);
            Assert.True(Column("NUMBER", isVirtual: "YES", defaultLength: 6).Column.HasDefault);
        }

        private static OracleEditTable Table(OracleEditTableRow? row = null, string status = "ENABLED", string key = "C", string dataType = "NUMBER")
            => new("S", "T", row ?? new OracleEditTableRow { Temporary = "N", External = "NO", ReadOnly = "NO" }, [new OracleColumnRow { ColumnName = "C", DataType = dataType, Nullable = "N" }],
                [new OracleEditKeyRow { Name = key, Position = 1, Status = status }], "AL32UTF8");

        [Fact]
        public void A_table_says_why_its_rows_cannot_be_changed()
        {
            Assert.True(Table().IsEditable);
            Assert.Null(Table().ReadOnlyReason);
            Assert.StartsWith("This is a temporary table", Table(new OracleEditTableRow { Temporary = "Y", External = "NO" }).ReadOnlyReason);
            Assert.StartsWith("This is an external table", Table(new OracleEditTableRow { Temporary = "N", External = "YES" }).ReadOnlyReason);
            Assert.StartsWith("This is a materialized view", Table(new OracleEditTableRow { Temporary = "N", External = "NO", MaterializedViews = 1 }).ReadOnlyReason);
            Assert.Contains("READ ONLY", Table(new OracleEditTableRow { Temporary = "N", External = "NO", ReadOnly = "YES" }).ReadOnlyReason);
            Assert.Contains("is disabled", Table(status: "DISABLED").ReadOnlyReason);
            Assert.StartsWith("The primary key column HIDDEN isn't one of the table's plain columns", Table(key: "HIDDEN").ReadOnlyReason);
            Assert.StartsWith("The primary key column \"C\" has the type ROWID", Table(dataType: "ROWID").ReadOnlyReason);
            Assert.False(Table(status: "DISABLED").IsEditable);
        }

        // Without one there is no reason: the app has its own words for that.
        [Fact]
        public void A_table_without_a_key_is_not_editable()
        {
            var table = new OracleEditTable("S", "T", new OracleEditTableRow { Temporary = "N", External = "NO" }, [new OracleColumnRow { ColumnName = "C", DataType = "NUMBER" }], [], "AL32UTF8");
            Assert.False(table.IsEditable);
            Assert.Null(table.ReadOnlyReason);
        }
    }
}

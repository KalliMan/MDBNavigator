using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.MySql.Tests
{
    // How a column of information_schema.COLUMNS is shown and edited.
    public class MySqlEditColumnTests
    {
        private static MySqlEditColumn Column(string dataType, string extra = "", string? columnDefault = null, bool isMariaDb = false, string? columnType = null)
            => new(new MySqlEditColumnRow { Name = "c", DataType = dataType, ColumnType = columnType ?? dataType, Extra = extra, ColumnDefault = columnDefault }, null, isMariaDb);

        [Theory]
        [InlineData("int", "Integer")]
        [InlineData("tinyint", "Integer")]
        [InlineData("decimal", "Decimal")]
        [InlineData("float", "Float")]
        [InlineData("double", "Double")]
        [InlineData("bit", "Bit")]
        [InlineData("year", "Year")]
        [InlineData("timestamp", "Timestamp")]
        [InlineData("longtext", "Text")]
        [InlineData("enum", "Enum")]
        [InlineData("set", "Set")]
        [InlineData("json", "Json")]
        [InlineData("uuid", "Typed")]
        [InlineData("inet6", "Typed")]
        [InlineData("blob", "Binary")]
        [InlineData("point", "Spatial")]
        [InlineData("geomcollection", "Spatial")]
        [InlineData("vector", "Vector")]
        [InlineData("something_new", "Other")]
        // The kind by its name: the enum is internal.
        public void Each_type_has_its_kind(string dataType, string kind) => Assert.Equal(kind, MySqlEditColumn.KindOf(dataType, isMariaDb: false).ToString());

        // MariaDB's vector reaches the driver as bytes.
        [Fact]
        public void MariaDBs_vector_is_binary() => Assert.Equal(MySqlEditKind.Binary, MySqlEditColumn.KindOf("vector", isMariaDb: true));

        [Fact]
        public void What_the_server_makes_or_the_tab_cannot_write_is_read_only()
        {
            Assert.Equal(ColumnReadOnlyReason.Generated, Column("int", "VIRTUAL GENERATED").Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Generated, Column("int", "STORED GENERATED").Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Binary, Column("varbinary").Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Binary, Column("geometry").Column.ReadOnly);
            Assert.Equal(ColumnReadOnlyReason.Unsupported, Column("vector").Column.ReadOnly);
            Assert.Null(Column("int", "auto_increment").Column.ReadOnly);
            Assert.Null(Column("timestamp", "DEFAULT_GENERATED on update CURRENT_TIMESTAMP").Column.ReadOnly);
            Assert.Null(Column("int", "INVISIBLE").Column.ReadOnly);
        }

        [Fact]
        public void A_default_is_what_the_server_fills_in()
        {
            Assert.True(Column("int", "auto_increment").Column.HasDefault);
            Assert.True(Column("int", "VIRTUAL GENERATED").Column.HasDefault);
            Assert.True(Column("int", columnDefault: "0").Column.HasDefault);
            Assert.False(Column("int").Column.HasDefault);
            // MariaDB writes DEFAULT NULL as NULL, and a default text 'NULL' with its quotes.
            Assert.False(Column("int", columnDefault: "NULL", isMariaDb: true).Column.HasDefault);
            Assert.True(Column("varchar", columnDefault: "'NULL'", isMariaDb: true).Column.HasDefault);
            Assert.True(Column("varchar", columnDefault: "NULL", isMariaDb: false).Column.HasDefault);
        }

        [Fact]
        public void A_timestamp_says_that_it_is_shown_in_UTC()
        {
            Assert.Equal("timestamp(3) (UTC)", Column("timestamp", columnType: "timestamp(3)").Column.DataTypeName);
            Assert.Equal("datetime(3)", Column("datetime", columnType: "datetime(3)").Column.DataTypeName);
        }

        [Fact]
        public void The_categories_are_the_result_grids()
        {
            Assert.Equal(DbTypeCategory.Number, Column("bit").Column.Category);
            Assert.Equal(DbTypeCategory.DateTime, Column("time").Column.Category);
            Assert.Equal(DbTypeCategory.Text, Column("enum").Column.Category);
            Assert.Equal(DbTypeCategory.Json, Column("json").Column.Category);
            Assert.Equal(DbTypeCategory.Binary, Column("point").Column.Category);
            Assert.Equal(DbTypeCategory.Other, Column("vector").Column.Category);
        }

        [Fact]
        public void A_key_column_of_a_type_without_a_text_to_find_it_by_says_so()
        {
            Assert.Equal("has the type json", Column("json").KeyProblem);
            Assert.Equal("has the type point", Column("point").KeyProblem);
            Assert.Null(Column("varbinary").KeyProblem);
            Assert.Null(Column("uuid", isMariaDb: true).KeyProblem);
        }

        // COLUMN_TYPE as both servers write it, in every sql_mode (measured): a quote doubled, a backslash and \0, \n, \r, \Z escaped;
        // a tab as it is.
        [Fact]
        public void The_members_are_read_from_the_column_type()
        {
            Assert.Equal(["a\nb", "c\td", "x\\y", "q'r", "z\u001aw", "nul\0l", " sp", "", "a,b"],
                MySqlEditColumn.MembersOf("enum('a\\nb','c\td','x\\\\y','q''r','z\\Zw','nul\\0l',' sp','','a,b')"));
            Assert.Equal(["x", "y"], MySqlEditColumn.MembersOf("set('x','y')"));
        }
    }
}

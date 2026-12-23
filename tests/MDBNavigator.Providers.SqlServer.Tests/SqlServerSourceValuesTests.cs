using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The SELECT of a copy to another database type. What comes back is tested against a server (SqlServerTransferReaderTests).
    public class SqlServerSourceValuesTests
    {
        private static SqlServerSourceColumnRow Row(string type, short maxLength = 0) => new() { Name = "c]d", TypeName = type, BaseTypeName = type, MaxLength = maxLength };

        [Theory]
        [InlineData("int", 4, "[c]]d]")]
        [InlineData("decimal", 9, "[c]]d]")]
        [InlineData("datetime", 8, "[c]]d]")]
        [InlineData("uniqueidentifier", 16, "[c]]d]")]
        [InlineData("varbinary", -1, "[c]]d]")]
        [InlineData("timestamp", 8, "[c]]d]")]
        [InlineData("image", 16, "CONVERT(varbinary(max), [c]]d])")]
        [InlineData("nvarchar", 20, "CONVERT(varbinary(20), [c]]d])")]
        [InlineData("nchar", 8, "CONVERT(varbinary(8), [c]]d])")]
        [InlineData("nvarchar", -1, "CONVERT(varbinary(max), [c]]d])")]
        [InlineData("ntext", 16, "CONVERT(varbinary(max), CONVERT(nvarchar(max), [c]]d]))")]
        [InlineData("varchar", 8000, "CONVERT(varbinary(8000), [c]]d])")]
        [InlineData("varchar", -1, "CONVERT(varbinary(max), [c]]d])")]
        [InlineData("text", 16, "CONVERT(varbinary(max), CONVERT(varchar(max), [c]]d]))")]
        [InlineData("xml", -1, "CONVERT(varbinary(max), CONVERT(nvarchar(max), [c]]d], 1))")]
        [InlineData("hierarchyid", 892, "CONVERT(varbinary(max), CONVERT(nvarchar(max), [c]]d]))")]
        [InlineData("geography", -1, "CONVERT(varbinary(max), CONVERT(nvarchar(max), [c]]d]))")]
        [InlineData("json", -1, "CONVERT(varbinary(max), CONVERT(nvarchar(max), [c]]d]))")]
        [InlineData("vector", 20, "CONVERT(varbinary(max), CONVERT(nvarchar(max), [c]]d]))")]
        public void How_each_type_is_asked_for(string type, short maxLength, string expected) => Assert.Equal(expected, SqlServerSourceValues.Selected(Row(type, maxLength)));

        // Two columns: which form the bytes have, and the bytes. Nothing longer than 4,000 characters is converted from the sql_variant itself.
        [Fact]
        public void How_a_sql_variant_is_asked_for() => Assert.Equal(
            "CASE WHEN SQL_VARIANT_PROPERTY([c]]d], 'BaseType') IN (N'char', N'varchar') THEN CONVERT(int, COLLATIONPROPERTY(CONVERT(nvarchar(128), SQL_VARIANT_PROPERTY([c]]d], 'Collation')), 'CodePage'))"
            + " WHEN SQL_VARIANT_PROPERTY([c]]d], 'BaseType') = N'float' THEN -8 WHEN SQL_VARIANT_PROPERTY([c]]d], 'BaseType') = N'real' THEN -4 ELSE 0 END, "
            + "CASE WHEN SQL_VARIANT_PROPERTY([c]]d], 'BaseType') IN (N'char', N'varchar') THEN CONVERT(varbinary(8000), [c]]d])"
            + " WHEN SQL_VARIANT_PROPERTY([c]]d], 'BaseType') = N'float' THEN CONVERT(varbinary(8000), [c]]d]) WHEN SQL_VARIANT_PROPERTY([c]]d], 'BaseType') = N'real' THEN CONVERT(varbinary(8000), [c]]d])"
            + " ELSE CASE WHEN SQL_VARIANT_PROPERTY([c]]d], 'BaseType') IN (N'date', N'time', N'datetime', N'datetime2', N'smalldatetime', N'datetimeoffset') THEN CONVERT(varbinary(max), CONVERT(nvarchar(max), [c]]d], 121))"
            + " WHEN SQL_VARIANT_PROPERTY([c]]d], 'BaseType') IN (N'money', N'smallmoney') THEN CONVERT(varbinary(max), CONVERT(nvarchar(max), [c]]d], 2))"
            + " WHEN SQL_VARIANT_PROPERTY([c]]d], 'BaseType') IN (N'binary', N'varbinary') THEN CONVERT(varbinary(max), CONVERT(nvarchar(max), CONVERT(varbinary(8000), [c]]d]), 1))"
            + " ELSE CONVERT(varbinary(max), CONVERT(nvarchar(max), [c]]d])) END END",
            SqlServerSourceValues.Selected(Row("sql_variant", 8016)));

        // SqlClient gives the server's 64-bit count as an int.
        [Theory]
        [InlineData(5, 5, true)]
        [InlineData(5, 4, false)]
        [InlineData(null, 0, false)]
        [InlineData(int.MaxValue, int.MaxValue, true)]
        [InlineData(null, int.MaxValue + 1L, true)]
        [InlineData(1, uint.MaxValue + 2L, true)]
        public void Rows_that_got_lost_are_noticed(int? sent, long arrived, bool isWhole) => Assert.Equal(isWhole, SqlServerTransferSource.IsWhole(sent, arrived));

        [Fact]
        public void The_columns_are_named_in_the_order_asked_for()
            => Assert.Equal("SELECT [c]]d], CONVERT(varbinary(20), [b]) FROM [my schema].[t]]]",
                SqlServerSourceValues.Select(new SharedTable { Schema = "my schema", Name = "t]", Columns = [] }, [Row("int"), Row("nvarchar", 20) with { Name = "b" }]));
    }
}

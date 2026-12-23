using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // What a SQL Server column and table are in shared types. The catalog queries themselves are tested against a server
    // (SqlServerTransferReaderTests in the API tests).
    public class SqlServerSourceColumnsTests
    {
        private static readonly SqlServerSourceTableRow PlainTable = new() { Schema = "dbo", Name = "t", AllowsSnapshot = true };

        // maxLength, precision and scale as sys.columns has them.
        private static SqlServerSourceColumnRow Row(string type, short maxLength = 0, byte precision = 0, byte scale = 0)
            => new() { Name = "c", TypeName = type, BaseTypeName = type, MaxLength = maxLength, Precision = precision, Scale = scale, IsNullable = true, CanRead = true };

        private static SharedTable Table(SqlServerSourceTableRow table, params SqlServerSourceColumnRow[] rows) => SqlServerSourceColumns.Table(table, rows, out _);

        private static SharedColumn Column(SqlServerSourceColumnRow row) => Assert.Single(Table(PlainTable, row).Columns);

        private static LeftOutColumn LeftOut(SqlServerSourceColumnRow row)
        {
            var table = Table(PlainTable, row);
            Assert.Empty(table.Columns);
            return Assert.Single(table.LeftOut);
        }

        [Theory]
        [InlineData("bit", 1, 1, 0, "Boolean", "bit")]
        [InlineData("tinyint", 1, 3, 0, "Int16", "tinyint")]
        [InlineData("smallint", 2, 5, 0, "Int16", "smallint")]
        [InlineData("int", 4, 10, 0, "Int32", "int")]
        [InlineData("bigint", 8, 19, 0, "Int64", "bigint")]
        [InlineData("decimal", 9, 10, 2, "Decimal(10,2)", "decimal(10,2)")]
        [InlineData("numeric", 17, 38, 38, "Decimal(38,38)", "numeric(38,38)")]
        [InlineData("money", 8, 19, 4, "Decimal(19,4)", "money")]
        [InlineData("smallmoney", 4, 10, 4, "Decimal(10,4)", "smallmoney")]
        [InlineData("real", 4, 24, 0, "Float32", "real")]
        [InlineData("float", 8, 53, 0, "Float64", "float")]
        [InlineData("char", 4, 0, 0, "Text(4)", "char(4)")]
        [InlineData("varchar", 8000, 0, 0, "Text(8000)", "varchar(8000)")]
        [InlineData("varchar", -1, 0, 0, "Text", "varchar(max)")]
        [InlineData("text", 16, 0, 0, "Text", "text")]
        [InlineData("nchar", 8, 0, 0, "Text(4)", "nchar(4)")]
        [InlineData("nvarchar", 8000, 0, 0, "Text(4000)", "nvarchar(4000)")]
        [InlineData("nvarchar", -1, 0, 0, "Text", "nvarchar(max)")]
        [InlineData("ntext", 16, 0, 0, "Text", "ntext")]
        [InlineData("binary", 4, 0, 0, "Binary(4)", "binary(4)")]
        [InlineData("varbinary", 100, 0, 0, "Binary(100)", "varbinary(100)")]
        [InlineData("varbinary", -1, 0, 0, "Binary", "varbinary(max)")]
        [InlineData("image", 16, 0, 0, "Binary", "image")]
        [InlineData("timestamp", 8, 0, 0, "Binary(8)", "rowversion")]
        [InlineData("date", 3, 10, 0, "Date", "date")]
        [InlineData("time", 5, 16, 7, "Time(7)", "time(7)")]
        [InlineData("time", 3, 8, 0, "Time(0)", "time(0)")]
        [InlineData("datetime2", 8, 27, 7, "DateTime(7)", "datetime2(7)")]
        [InlineData("datetime", 8, 23, 3, "DateTime(3)", "datetime")]
        [InlineData("smalldatetime", 4, 16, 0, "DateTime(0)", "smalldatetime")]
        [InlineData("datetimeoffset", 10, 30, 3, "Instant(3)", "datetimeoffset(3)")]
        [InlineData("uniqueidentifier", 16, 0, 0, "Uuid", "uniqueidentifier")]
        [InlineData("json", -1, 0, 0, "Json", "json")]
        public void A_type_with_a_shared_one(string type, short maxLength, byte precision, byte scale, string expected, string shown)
        {
            var column = Column(Row(type, maxLength, precision, scale));

            Assert.Equal((expected, shown, false), (column.Type.ToString(), column.SourceType, column.IsAsText));
        }

        // vector only by its name: it is SQL Server 2025's.
        [Theory]
        [InlineData("xml", -1, "Text", "xml")]
        [InlineData("hierarchyid", 892, "Text(4000)", "hierarchyid")]
        [InlineData("sql_variant", 8016, "Text", "sql_variant")]
        [InlineData("geometry", -1, "Text", "geometry")]
        [InlineData("geography", -1, "Text", "geography")]
        [InlineData("vector", 20, "Text", "vector(3)")]
        public void These_go_as_text(string type, short maxLength, string expected, string shown)
        {
            var column = Column(Row(type, maxLength));

            Assert.Equal((expected, shown, true), (column.Type.ToString(), column.SourceType, column.IsAsText));
        }

        [Theory]
        [InlineData("nvarchar", null, "a text has half of a character (a surrogate without its pair)")]
        [InlineData("nchar", 1250, "a text has half of a character (a surrogate without its pair)")]
        [InlineData("ntext", 1250, "a text has half of a character (a surrogate without its pair)")]
        [InlineData("varchar", 1250, null)]
        [InlineData("char", 874, null)]
        [InlineData("varchar", 932, "a text has bytes that are no character of its code page")]
        [InlineData("text", 936, "a text has bytes that are no character of its code page")]
        [InlineData("char", 949, "a text has bytes that are no character of its code page")]
        [InlineData("varchar", 950, "a text has bytes that are no character of its code page")]
        [InlineData("varchar", 65001, "a text has bytes that are no character of its code page")]
        [InlineData("sql_variant", null, "a text has half of a character (a surrogate without its pair) or bytes that are no character of its code page")]
        [InlineData("xml", null, null)]
        [InlineData("datetimeoffset", null, null)]
        [InlineData("float", null, null)]
        [InlineData("decimal", null, null)]
        public void A_type_with_values_that_stop_the_copy_says_so(string type, int? codePage, string? expected)
            => Assert.Equal(expected, Column(Row(type, 10, 10) with { CodePage = codePage }).StopsIf);

        [Fact]
        public void Name_NULL_and_key_are_the_columns()
        {
            var column = Column(Row("int") with { Name = "Order Id", IsNullable = false, KeyPosition = 2 });

            Assert.Equal(("Order Id", false, 2), (column.Name, column.IsNullable, column.KeyPosition));
            Assert.True(Column(Row("int")).IsNullable);
        }

        [Fact]
        public void An_alias_type_is_named_with_its_base_type()
        {
            Assert.Equal("Name (nvarchar(50))", Column(Row("nvarchar", 100) with { TypeName = "Name" }).SourceType);
            Assert.Equal("sysname (nvarchar(128))", Column(Row("nvarchar", 256) with { TypeName = "sysname" }).SourceType);
            Assert.Equal("The blanks that fill up a char are left out.", Assert.Single(Column(Row("char", 4) with { TypeName = "Code" }).Remarks).Text);
        }

        [Theory]
        [InlineData("char", TransferRemarkWeight.Fact, "The blanks that fill up a char are left out.")]
        [InlineData("nchar", TransferRemarkWeight.Fact, "The blanks that fill up a char are left out.")]
        [InlineData("geometry", TransferRemarkWeight.Loss, "The number of the coordinate system (SRID) isn't in the text.")]
        [InlineData("geography", TransferRemarkWeight.Loss, "The number of the coordinate system (SRID) isn't in the text.")]
        [InlineData("sql_variant", TransferRemarkWeight.Loss, "The type that each value has isn't copied.")]
        public void What_a_type_loses_is_said(string type, TransferRemarkWeight weight, string text)
            => Assert.Equal([new TransferRemark(weight, text)], Column(Row(type, 4)).Remarks);

        [Fact]
        public void A_mask_is_not_copied()
            => Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "Its mask isn't copied: who may read the copy sees the real values.")], Column(Row("int") with { IsMasked = true }).Remarks);

        // An identity, or the next number of a sequence as the default: the catalog query gives the step of both.
        [Theory]
        [InlineData("tinyint", "1", true, null)]
        [InlineData("smallint", "1", true, null)]
        [InlineData("int", "1", true, null)]
        [InlineData("bigint", "10", true, "The source numbers this column in steps of 10, which isn't copied.")]
        [InlineData("int", "-1", true, "The source numbers this column in steps of -1, which isn't copied.")]
        [InlineData("int", null, false, null)]
        // SharedColumn.IsNumbered is for whole numbers only.
        [InlineData("nvarchar", "5", false, null)]
        [InlineData("decimal", "5", false, null)]
        public void Numbered_columns(string type, string? increment, bool isNumbered, string? remark)
        {
            var column = Column(Row(type, 10, 10) with { Increment = increment });

            Assert.Equal(isNumbered, column.IsNumbered);
            Assert.Equal(remark is null ? [] : [new TransferRemark(TransferRemarkWeight.Loss, remark)], column.Remarks);
        }

        [Fact]
        public void An_identity_of_a_decimal_is_not_copied()
        {
            var column = Column(Row("decimal", 5, 5) with { IsIdentity = true, Increment = "1" });

            Assert.False(column.IsNumbered);
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "The source numbers this column, which isn't copied for decimal.")], column.Remarks);
        }

        [Fact]
        public void Columns_that_are_left_out()
        {
            var row = Row("nvarchar", 20);

            Assert.Equal(new LeftOutColumn("c", "nvarchar(10)", "you aren't allowed to read it", true), LeftOut(row with { CanRead = false, KeyPosition = 1, IsMaskedForLogin = true }));
            Assert.Equal(new LeftOutColumn("c", "nvarchar(10)", "it is encrypted (Always Encrypted), and the app doesn't have its key", false), LeftOut(row with { IsEncrypted = true }));
            Assert.Equal(new LeftOutColumn("c", "xml", "it is a column set, which only shows the sparse columns together", false), LeftOut(Row("xml", -1) with { IsColumnSet = true }));
            Assert.Equal(new LeftOutColumn("c", "nvarchar(10)", "you see it only masked (you don't have the UNMASK permission)", false), LeftOut(row with { IsMasked = true, IsMaskedForLogin = true }));
            Assert.Equal(new LeftOutColumn("c", "nvarchar(10)", "it is computed, and you see columns of this table only masked (you don't have the UNMASK permission)", false), LeftOut(row with { IsComputed = true, IsMaskedForLogin = true }));
            Assert.Equal(new LeftOutColumn("c", "Point3D", "the app can't read the values of a CLR type of the database's own", false), LeftOut(new() { Name = "c", TypeName = "Point3D", CanRead = true }));
            Assert.Equal(new LeftOutColumn("c", "unknown type", "the app can't read the values of a CLR type of the database's own", false), LeftOut(new() { Name = "c", CanRead = true }));
            Assert.Equal(new LeftOutColumn("c", "halfvec", "the app doesn't know its type", false), LeftOut(Row("halfvec")));
        }

        [Fact]
        public void The_table()
        {
            var table = Table(PlainTable with { Rows = 7 }, Row("int") with { Name = "a" }, Row("int") with { Name = "b", CanRead = false }, Row("bit") with { Name = "c" });

            Assert.Equal(("dbo", "t", 7L), (table.Schema, table.Name, table.EstimatedRows));
            Assert.Equal(["a", "c"], table.Columns.Select(column => column.Name));
            Assert.Equal(["b"], table.LeftOut.Select(column => column.Name));
            Assert.Empty(table.Remarks);
            // The catalog says 0 also for a table that it hasn't counted.
            Assert.Null(Table(PlainTable, Row("int")).EstimatedRows);
        }

        [Fact]
        public void Each_column_keeps_its_catalog_row()
        {
            var rows = new[] { Row("int") with { Name = "a" }, Row("int") with { Name = "b", CanRead = false }, Row("bit") with { Name = "c" } };

            var table = SqlServerSourceColumns.Table(PlainTable, rows, out var sources);

            Assert.Equal([rows[0], rows[2]], table.Columns.Select(column => sources[column]));
        }

        [Fact]
        public void What_the_table_loses_is_said()
        {
            static TransferRemark[] Remarks(SqlServerSourceTableRow table) => [.. Table(table, Row("int")).Remarks];
            static TransferRemark Blocks(string text) => new(TransferRemarkWeight.Blocks, text);
            static TransferRemark Loss(string text) => new(TransferRemarkWeight.Loss, text);

            Assert.Equal([Blocks("This is a graph table. Its nodes and edges belong to their own database, so it can't be copied.")], Remarks(PlainTable with { IsGraph = true }));
            Assert.Equal([Blocks("This is an external table. Its rows are in another place, so it can't be copied from here.")], Remarks(PlainTable with { IsExternal = true }));
            Assert.Equal([Loss("Row-level security is on for this table, so only the rows that you may see are copied.")], Remarks(PlainTable with { HasRowFilter = true }));
            Assert.Equal([Loss("Only the table's current rows are copied, not their history.")], Remarks(PlainTable with { HasHistory = true }));
            Assert.Equal([Loss("The primary key isn't copied, because it is disabled in the source.")], Remarks(PlainTable with { HasDisabledKey = true }));
            Assert.Equal([Loss("The source database doesn't allow snapshot isolation, so rows that someone changes during the copy may be missing, doubled or half old.")], Remarks(PlainTable with { AllowsSnapshot = false }));
            // One statement sees one moment in these.
            Assert.Empty(Remarks(PlainTable with { AllowsSnapshot = false, ReadsCommittedSnapshot = true }));
            Assert.Empty(Remarks(PlainTable with { AllowsSnapshot = false, IsMemoryOptimized = true }));
        }

        [Fact]
        public void Without_a_column_to_read_the_copy_is_blocked()
        {
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Blocks, "You aren't allowed to read this table.")], Table(PlainTable, Row("int") with { CanRead = false }).Remarks);
            // Another reason stands at each column, and TransferReview says that nothing can be copied.
            Assert.Empty(Table(PlainTable, Row("int") with { IsEncrypted = true }).Remarks);
        }

        // At SNAPSHOT the server refuses a memory-optimized table.
        [Theory]
        [InlineData(true, false, true)]
        [InlineData(true, true, false)]
        [InlineData(false, false, false)]
        public void When_the_snapshot_is_used(bool allows, bool isMemoryOptimized, bool expected)
            => Assert.Equal(expected, (PlainTable with { AllowsSnapshot = allows, IsMemoryOptimized = isMemoryOptimized }).TakesSnapshot);
    }
}

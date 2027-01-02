using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // Which shared type each of Oracle's has, how its values are asked for, and what the review says of it. That the values arrive is in OracleTransferReaderTests.
    public class OracleSourceColumnsTests
    {
        private static OracleCopyColumn Column(string type, string? definition = null, string? identity = null, string? options = null, string? owner = null, bool isInvisible = false)
            => OracleTableCopySqlTests.Column("C", type, definition, identity: identity, options: options, owner: owner, isInvisible: isInvisible);

        private static OracleSourceColumn Read(OracleCopyColumn column, int? key = null) => OracleSourceColumns.Column(column, key)!;

        [Theory]
        [InlineData("NUMBER", "Decimal")]
        [InlineData("NUMBER(1)", "Int16")]
        [InlineData("NUMBER(4)", "Int16")]
        [InlineData("NUMBER(5)", "Int32")]
        [InlineData("NUMBER(9)", "Int32")]
        [InlineData("NUMBER(10)", "Int64")]
        [InlineData("NUMBER(18)", "Int64")]
        [InlineData("NUMBER(19)", "Decimal(19,0)")]
        [InlineData("NUMBER(38)", "Decimal(38,0)")]
        [InlineData("NUMBER(10,2)", "Decimal(10,2)")]
        // Whole hundreds of up to seven digits, and zeros behind the point first.
        [InlineData("NUMBER(5,-2)", "Int32")]
        [InlineData("NUMBER(38,-84)", "Decimal(122,0)")]
        [InlineData("NUMBER(2,5)", "Decimal(5,5)")]
        [InlineData("FLOAT(53)", "Decimal")]
        [InlineData("BINARY_FLOAT", "Float32")]
        [InlineData("BINARY_DOUBLE", "Float64")]
        [InlineData("BOOLEAN", "Boolean")]
        [InlineData("DATE", "DateTime(0)")]
        [InlineData("TIMESTAMP(0)", "DateTime(0)")]
        [InlineData("TIMESTAMP(6)", "DateTime(6)")]
        [InlineData("TIMESTAMP(9)", "DateTime(7)")]
        [InlineData("TIMESTAMP(3) WITH TIME ZONE", "Instant(3)")]
        [InlineData("TIMESTAMP(8) WITH LOCAL TIME ZONE", "Instant(7)")]
        [InlineData("VARCHAR2(20 CHAR)", "Text(20)")]
        [InlineData("VARCHAR2(20 BYTE)", "Text(20)")]
        [InlineData("NCHAR(7)", "Text(7)")]
        [InlineData("CLOB", "Text")]
        [InlineData("NCLOB", "Text")]
        [InlineData("LONG", "Text")]
        [InlineData("JSON", "Json")]
        [InlineData("RAW(16)", "Binary(16)")]
        [InlineData("BLOB", "Binary")]
        [InlineData("LONG RAW", "Binary")]
        [InlineData("ROWID", "Text(18)")]
        [InlineData("UROWID", "Text")]
        [InlineData("VECTOR", "Text")]
        public void Each_type_has_a_shared_one(string type, string shared)
        {
            var column = Read(Column(type), key: 2).Shared;

            Assert.Equal(shared, column.Type.ToString());
            Assert.Equal(2, column.KeyPosition);
            Assert.Equal(type is "ROWID" or "UROWID" or "VECTOR", column.IsAsText);
        }

        // A NUMBER(*,s), of which the catalog has only the digits after the point, can hold more than 38.
        [Fact]
        public void A_number_without_a_precision_but_with_a_scale_can_have_too_many_digits()
        {
            var column = OracleSourceColumns.Column(new OracleCopyColumn(new OracleColumnRow { ColumnName = "C", DataType = "NUMBER", Scale = 0, Nullable = "Y" }), null)!.Shared;

            Assert.Equal("Decimal(38,0)", column.Type.ToString());
            Assert.Equal("a number has more than 38 digits", column.StopsIf);
            Assert.Null(Read(Column("NUMBER(38)")).Shared.StopsIf);
            Assert.Null(Read(Column("NUMBER")).Shared.StopsIf);
        }

        [Theory]
        [InlineData("BFILE", null)]
        [InlineData("ADDRESS", "SHOP")]
        // Somebody's own type of a known name.
        [InlineData("ROWID", "SHOP")]
        [InlineData("VECTOR", "SHOP")]
        [InlineData("VARCHAR2(5)", "SHOP")]
        public void Other_types_are_left_out(string type, string? owner)
        {
            Assert.Null(OracleSourceColumns.Column(Column(type, owner: owner), null));
            var left = OracleSourceColumns.LeftOut(Column(type, owner: owner), true);
            Assert.Equal(("C", true), (left.Name, left.IsInKey));
        }

        [Theory]
        [InlineData("DATE", "TO_CHAR(C, 'SYYYY-MM-DD HH24:MI:SS')")]
        [InlineData("TIMESTAMP(9)", "TO_CHAR(C, 'SYYYY-MM-DD HH24:MI:SS.FF9')")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "TO_CHAR(C, 'SYYYY-MM-DD HH24:MI:SS.FF9TZH:TZM')")]
        [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", "TO_CHAR(SYS_EXTRACT_UTC(C), 'SYYYY-MM-DD HH24:MI:SS.FF9\"+00:00\"')")]
        [InlineData("VECTOR", "VECTOR_SERIALIZE(C RETURNING CLOB)")]
        [InlineData("ROWID", "ROWIDTOCHAR(C)")]
        [InlineData("NUMBER", "C")]
        [InlineData("UROWID", "C")]
        [InlineData("LONG", "C")]
        public void The_server_writes_the_values_that_the_driver_changes(string type, string select) => Assert.Equal(select, Read(Column(type)).Select);

        [Theory]
        [InlineData("NUMBER(9)", null, "BY DEFAULT", "INCREMENT BY: 1", true, "")]
        [InlineData("NUMBER(9)", null, "ALWAYS", "INCREMENT BY: 10", true, "Loss The source numbers this column in steps of 10, which isn't copied.")]
        [InlineData("NUMBER(9)", "\"SHOP\".\"SQ\".\"NEXTVAL\"", null, null, true, "Loss The source numbers this column with a sequence. Its steps and limits aren't copied.")]
        [InlineData("NUMBER(38)", "sq.nextval", null, null, true, "Loss The source numbers this column with a sequence. Its steps and limits aren't copied.")]
        [InlineData("NUMBER", null, "ALWAYS", "INCREMENT BY: 1", false, "Loss The source numbers this column, which isn't copied for NUMBER: it can hold other numbers than whole ones.")]
        // More than the next number, or something that only looks like one.
        [InlineData("NUMBER(9)", "sq.nextval + 1", null, null, false, "")]
        [InlineData("NUMBER(9)", "sq.currval", null, null, false, "")]
        [InlineData("NUMBER(9)", "7", null, null, false, "")]
        public void A_numbered_column_is_recognised(string type, string? definition, string? identity, string? options, bool isNumbered, string remarks)
        {
            var column = Read(Column(type, definition, identity, options)).Shared;

            Assert.Equal(isNumbered, column.IsNumbered);
            Assert.Equal(remarks, string.Join("|", column.Remarks.Select(remark => $"{remark.Weight} {remark.Text}")));
        }

        [Theory]
        [InlineData("TIMESTAMP(9)", "Loss 7 digits of a second are copied; an eighth and a ninth are cut.")]
        [InlineData("TIMESTAMP(7)", "")]
        [InlineData("TIMESTAMP(8) WITH TIME ZONE", "Loss 7 digits of a second are copied; an eighth and a ninth are cut.|Loss A time zone that is stored as a region's name, such as Europe/Berlin, becomes its offset at that moment.")]
        [InlineData("CHAR(4)", "Fact The blanks that fill up a char are left out.")]
        [InlineData("VARCHAR2(4)", "")]
        [InlineData("JSON", "Loss JSON of Oracle can hold dates, binary data and floating-point numbers, which are plain texts and numbers in the copy.")]
        public void The_review_names_what_is_lost(string type, string remarks)
            => Assert.Equal(remarks, string.Join("|", Read(Column(type)).Shared.Remarks.Select(remark => $"{remark.Weight} {remark.Text}")));

        [Fact]
        public void An_invisible_column_is_named() => Assert.Contains(Read(Column("DATE", isInvisible: true)).Shared.Remarks, remark => remark.Text.StartsWith("The column is invisible", StringComparison.Ordinal));

        [Fact]
        public void The_tables_own_remarks()
        {
            OracleCopyTable Table(string temporary = "N", string external = "NO") => new("SHOP", "T", new OracleCopyTableRow { Temporary = temporary, External = external }, [], new(1, 2, "DB", "AL32UTF8"));
            string Said(OracleCopyTable table, bool canRead = true, bool hasPolicy = false) => string.Join("|", OracleSourceColumns.TableRemarks(table, canRead, hasPolicy).Select(remark => $"{remark.Weight} {remark.Text[..20]}"));

            Assert.Equal("", Said(Table()));
            Assert.Equal("Blocks This is a temporary ", Said(Table(temporary: "Y"), canRead: false));
            Assert.Equal("Blocks You aren't allowed t", Said(Table(), canRead: false));
            Assert.Equal("Loss The rows are in a fi|Loss The table has a secu", Said(Table(external: "YES"), hasPolicy: true));
        }
    }
}

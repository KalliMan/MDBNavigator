using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // Which texts of a file a column takes, and how the script writes them. The rules for a value are Edit Data's (OracleEditValueTests); here is what files have besides.
    public class OracleImportColumnTests
    {
        private static readonly OracleSession Session = new(1, 2, "DB host inst PDB", "AL32UTF8");

        private static OracleImportColumn New(ImportColumnType type, int version = 23, OracleSession? session = null) => new("C", type, session ?? Session, new OracleServerInfo(version));

        private static OracleImportColumn Existing(string type, OracleSession? session = null, bool isNullable = true) => new(OracleTableCopySqlTests.Column("C", type, isNullable: isNullable), session ?? Session);

        [Theory]
        [InlineData(ImportColumnType.Text, "CLOB")]
        [InlineData(ImportColumnType.Jsonb, "CLOB")]
        [InlineData(ImportColumnType.Integer, "NUMBER(10)")]
        [InlineData(ImportColumnType.BigInt, "NUMBER(19)")]
        [InlineData(ImportColumnType.Numeric, "NUMBER")]
        [InlineData(ImportColumnType.Boolean, "BOOLEAN")]
        [InlineData(ImportColumnType.Date, "DATE")]
        [InlineData(ImportColumnType.Timestamp, "TIMESTAMP")]
        [InlineData(ImportColumnType.TimestampTz, "TIMESTAMP WITH TIME ZONE")]
        [InlineData(ImportColumnType.Uuid, "VARCHAR2(36)")]
        public void Each_type_has_its_own_in_a_new_table(ImportColumnType type, string text) => Assert.Equal(text, New(type).NewType);

        [Fact]
        public void Older_servers_and_other_character_sets_get_what_they_have()
        {
            Assert.Equal("NUMBER(1)", New(ImportColumnType.Boolean, version: 21).NewType);
            Assert.Equal("1", New(ImportColumnType.Boolean, version: 21).Literal(New(ImportColumnType.Boolean, version: 21).Read("yes").Text));
            Assert.Equal("NCLOB", New(ImportColumnType.Text, session: Session with { Charset = "WE8MSWIN1252" }).NewType);
        }

        [Theory]
        [InlineData(ImportColumnType.Integer, " 7 ", "7", "7")]
        [InlineData(ImportColumnType.Numeric, "1e3", "1000", "1000")]
        [InlineData(ImportColumnType.Boolean, "Off", "false", "FALSE")]
        [InlineData(ImportColumnType.Text, " x ", " x ", "TO_CLOB(' x ')")]
        [InlineData(ImportColumnType.Date, "2026-01-05", "2026-01-05 00:00:00", null)]
        [InlineData(ImportColumnType.Timestamp, "2026-01-05T9:05", "2026-01-05 09:05:00", null)]
        [InlineData(ImportColumnType.Timestamp, "2026-01-05 09:05:01.1200000", "2026-01-05 09:05:01.12", null)]
        [InlineData(ImportColumnType.TimestampTz, "2026-01-05 09:05:01Z", "2026-01-05 09:05:01 +00:00", null)]
        [InlineData(ImportColumnType.TimestampTz, "2026-01-05 09:05:01", "2026-01-05 09:05:01 +00:00", null)]
        [InlineData(ImportColumnType.TimestampTz, "2026-01-05 09:05:01-0330", "2026-01-05 09:05:01 -03:30", null)]
        [InlineData(ImportColumnType.TimestampTz, "2026-01-05", "2026-01-05 00:00:00 +00:00", null)]
        [InlineData(ImportColumnType.Uuid, " 6F9619FF-8b86-d011-b42d-00c04fc964ff ", "6F9619FF-8b86-d011-b42d-00c04fc964ff", "'6F9619FF-8b86-d011-b42d-00c04fc964ff'")]
        public void A_files_ways_to_write_a_value_are_read(ImportColumnType type, string value, string text, string? literal)
        {
            var column = New(type);

            Assert.Equal(new OracleEditText(text, null), column.Read(value));
            if (literal is not null)
            {
                Assert.Equal(literal, column.Literal(text));
            }
        }

        [Theory]
        [InlineData(ImportColumnType.Integer, "007", "a number doesn't keep the 0 or the + at the beginning. Choose CLOB for the column to keep its values as they are")]
        [InlineData(ImportColumnType.Numeric, "+4912345678", "a number doesn't keep the 0 or the + at the beginning. Choose CLOB for the column to keep its values as they are")]
        [InlineData(ImportColumnType.Integer, "12345678901", "it has more digits than NUMBER(10) keeps. Choose CLOB for the column to keep its values as they are")]
        [InlineData(ImportColumnType.Date, "2026-02-30", "the calendar has no such date or time. Choose CLOB for the column to keep its values as they are")]
        [InlineData(ImportColumnType.Boolean, "2", "it takes true or false, yes or no, on or off, 1 or 0. Choose CLOB for the column to keep its values as they are")]
        [InlineData(ImportColumnType.Timestamp, "2026-01-05 09:05:01Z", "TIMESTAMP(6) has no time zone, so the offset would be lost. Choose CLOB for the column to keep its values as they are")]
        public void What_a_new_column_would_change_is_refused(ImportColumnType type, string value, string problem) => Assert.Equal(new OracleEditText(null, problem), New(type).Read(value));

        [Theory]
        [InlineData("NUMBER", "007", "7")]
        [InlineData("NUMBER(1)", "true", "1")]
        [InlineData("NUMBER(1)", "7", "7")]
        [InlineData("NUMBER(5,-2)", "1200", "1200")]
        [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", "2026-01-05 01:00:00+02:00", "2026-01-04 23:00:00")]
        public void An_existing_column_takes_more(string type, string value, string text) => Assert.Equal(new OracleEditText(text, null), Existing(type).Read(value));

        [Theory]
        [InlineData("NUMBER(4,2)", "100", "it has more digits than NUMBER(4,2) keeps")]
        [InlineData("NUMBER(3,5)", "0.01", "it has more digits than NUMBER(3,5) keeps")]
        [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", "0001-01-01 00:00:00+02:00", "with an offset it must be a date and time that the calendar has, in the years 1 to 9999")]
        public void What_an_existing_column_would_change_is_refused(string type, string value, string problem) => Assert.Equal(new OracleEditText(null, problem), Existing(type).Read(value));

        // Also where a session writes 0,5.
        [Theory]
        [InlineData("BINARY_FLOAT", "0.5", "0.5F")]
        [InlineData("BINARY_DOUBLE", "-1.5e300", "-1.5E+300D")]
        [InlineData("BINARY_DOUBLE", "nan", "TO_BINARY_DOUBLE('NaN')")]
        public void The_script_writes_floating_point_numbers_as_numbers(string type, string value, string literal) => Assert.Equal(literal, Existing(type).Literal(Existing(type).Read(value).Text));

        // The server's calendar had the day, and .NET's doesn't.
        [Fact]
        public void A_day_before_the_Gregorian_calendar_is_left_to_the_server() => Assert.Equal(new OracleEditText("1500-02-29 00:00:00", null), Existing("DATE").Read("1500-02-29"));

        // A file without a value and one with an empty text are the same to Oracle.
        [Fact]
        public void Empty_is_NULL_and_a_column_without_NULL_says_so()
        {
            foreach (var type in new[] { "VARCHAR2(5)", "CLOB", "NUMBER" })
            {
                Assert.Equal(new OracleEditText(null, null), Existing(type).Read(""));
                Assert.Equal(new OracleEditText(null, null), Existing(type).Read(null));
                Assert.Equal("the column takes no NULL, and to Oracle an empty text is NULL", Existing(type, isNullable: false).Read("").Problem);
                Assert.Equal("the column takes no NULL, and the file has no value here", Existing(type, isNullable: false).Read(null).Problem);
            }
            Assert.Equal("NULL", Existing("CLOB").Literal(null));
        }

        [Fact]
        public void A_region_is_left_to_Edit_Data()
        {
            var column = Existing("TIMESTAMP(6) WITH TIME ZONE");

            Assert.True(OracleImportColumn.HasRegion(column.Edit, column.Read("2026-01-05 09:05:01 Europe/Berlin").Text!));
            Assert.False(OracleImportColumn.HasRegion(column.Edit, column.Read("2026-01-05 09:05:01 +01:00").Text!));
        }

        [Fact]
        public void Columns_that_no_file_can_fill_are_named()
        {
            Assert.Contains("is computed from others", OracleImportColumn.Problem(OracleTableCopySqlTests.Column("C", "NUMBER", "1", isVirtual: true)));
            Assert.Contains("GENERATED ALWAYS", OracleImportColumn.Problem(OracleTableCopySqlTests.Column("C", "NUMBER", "s", identity: "ALWAYS")));
            Assert.Contains("has the type BLOB", OracleImportColumn.Problem(OracleTableCopySqlTests.Column("C", "BLOB")));
            Assert.Null(OracleImportColumn.Problem(OracleTableCopySqlTests.Column("C", "NUMBER", "s", identity: "BY DEFAULT")));
        }

        [Fact]
        public void The_script_writes_one_row_in_each_statement()
        {
            List<OracleImportColumn> columns = [new("ID", ImportColumnType.Integer, Session, new OracleServerInfo(21)), new("my name", ImportColumnType.Text, Session, new OracleServerInfo(21))];

            Assert.Equal("""
                -- Import into ITEMS: the first 2 rows of the file. Import sends every row.

                INSERT INTO ITEMS (ID, "my name")
                VALUES (1, TO_CLOB('a'));
                INSERT INTO ITEMS (ID, "my name")
                VALUES (NULL, NULL);

                COMMIT;
                """.ReplaceLineEndings("\n"), OracleTableImportSql.Script("ITEMS", columns, [["1", "a"], [null, null]], moreRows: true, isNew: false));
            Assert.Equal("CREATE TABLE S.T (\n    ID NUMBER(10),\n    \"my name\" CLOB\n)", OracleTableImportSql.CreateTable("S.T", columns));
        }

        [Fact]
        public void A_table_has_at_most_1000_columns()
        {
            var spec = new TableImportSpec { Schema = "S", Table = "T", Mode = TableImportMode.Create, Columns = [.. Enumerable.Range(0, 1001).Select(i => new ImportColumn($"C{i}", ImportColumnType.Integer))] };

            Assert.Equal("A table can have at most 1,000 columns in Oracle, and 1,001 were chosen.", Assert.Throws<InvalidScriptException>(() => OracleTableImportSql.NewColumns(spec, Session, new OracleServerInfo(23))).Message);
        }
    }
}

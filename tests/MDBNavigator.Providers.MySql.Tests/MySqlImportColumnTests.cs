using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.MySql.Tests
{
    // Which texts of a file a column takes, and as what. That the servers store them so is tested against real ones
    // (API tests, MySqlCsvImportTests); what Edit Data takes, in MySqlEditValueTests.
    public class MySqlImportColumnTests
    {
        private static MySqlImportColumn New(ImportColumnType type, bool isMariaDb = false) => new("c", type, isMariaDb);

        private static MySqlImportColumn Existing(string columnType, string? set = null, bool nullable = true, bool isMariaDb = false, string? line = null)
        {
            var type = columnType.Split('(', ' ')[0];
            var numbers = columnType.Contains('(') && !columnType.Contains('\'') ? columnType.Split('(', ')')[1].Split(',') : [];
            var isText = type.Contains("char") || type.Contains("text") || type is "enum" or "set";
            return new MySqlImportColumn(new MySqlCopyColumn(new MySqlEditColumnRow
            {
                Name = "c", DataType = type, ColumnType = columnType, IsNullable = nullable, CharacterSet = isText ? set ?? "utf8mb4" : null, Collation = isText ? (set ?? "utf8mb4") + "_bin" : null,
                NumericScale = numbers.Length == 2 ? long.Parse(numbers[1]) : type == "decimal" ? 0 : null, DateTimePrecision = numbers.Length == 1 && type.Contains("time") ? long.Parse(numbers[0]) : null,
                OctetLength = type is "binary" or "varbinary" ? long.Parse(numbers[0]) : 65535, MaxLength = numbers.Length == 1 && isText ? long.Parse(numbers[0]) : null
            }, isMariaDb, line is null ? new MySqlColumnDefinition { Name = "c" } : MySqlTableDefinition.Parse($"CREATE TABLE `t` (\n  {line}\n)").Columns.Single()), isMariaDb);
        }

        private const string Longtext = ". Choose longtext for the column to keep its values as they are";

        [Theory]
        [InlineData(ImportColumnType.Text, "  007 ", "  007 ")]
        [InlineData(ImportColumnType.Integer, " -12 ", "-12")]
        [InlineData(ImportColumnType.Integer, "+12", "12")]
        [InlineData(ImportColumnType.BigInt, "0", "0")]
        [InlineData(ImportColumnType.Numeric, "1.5E-7", "0.0000001500")]
        [InlineData(ImportColumnType.Numeric, "-.5e1", "-5.0000000000")]
        [InlineData(ImportColumnType.Boolean, "Yes", "1")]
        [InlineData(ImportColumnType.Boolean, " f ", "0")]
        [InlineData(ImportColumnType.Date, "2024-02-29", "2024-02-29")]
        [InlineData(ImportColumnType.Date, "2024-02-29 00:00:00", "2024-02-29")]
        [InlineData(ImportColumnType.Timestamp, "2024-01-02T03:04", "2024-01-02 03:04:00")]
        [InlineData(ImportColumnType.Timestamp, "2024-01-02", "2024-01-02 00:00:00")]
        [InlineData(ImportColumnType.Timestamp, "2024-01-02 03:04:05.1234560000", "2024-01-02 03:04:05.123456")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-02 03:04:05.5", "2024-01-02 03:04:05.5")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-01T00:30:00Z", "2024-01-01 00:30:00")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-01T00:30:07.25+05:30", "2023-12-31 19:00:07.25")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-01 00:30 -0130", "2024-01-01 02:00:00")]
        [InlineData(ImportColumnType.TimestampTz, "9999-12-31 23:59:59.999999+00", "9999-12-31 23:59:59.999999")]
        [InlineData(ImportColumnType.Uuid, " 6F9619FF-8b86-D011-B42D-00C04FC964FF", "6F9619FF-8b86-D011-B42D-00C04FC964FF")]
        [InlineData(ImportColumnType.Jsonb, "{\"a\":  1.50}", "{\"a\":  1.50}")]
        public void A_new_column_reads(ImportColumnType type, string value, string text) => Assert.Equal(new MySqlEditText(text, null), New(type).Read(value));

        [Theory]
        [InlineData(ImportColumnType.Integer, "", "a whole number is written in digits, with a minus sign in front when it is negative")]
        [InlineData(ImportColumnType.Integer, "1e3", "a whole number is written in digits, with a minus sign in front when it is negative")]
        [InlineData(ImportColumnType.Integer, "007", "a number doesn't keep the 0 or the + at the beginning")]
        [InlineData(ImportColumnType.BigInt, "+491701234567", "a number doesn't keep the 0 or the + at the beginning")]
        [InlineData(ImportColumnType.Numeric, "00.5", "a number doesn't keep the 0 or the + at the beginning")]
        [InlineData(ImportColumnType.Numeric, "1,5", "a number is written in digits with a point, without thousands separators or an exponent")]
        [InlineData(ImportColumnType.Numeric, "1e-31", "with this value the column needs more digits than a decimal can have (65, of them 30 after the point)")]
        [InlineData(ImportColumnType.Numeric, "1e9999", "with this value the column needs more digits than a decimal can have (65, of them 30 after the point)")]
        [InlineData(ImportColumnType.Boolean, "2", "boolean takes true or false, yes or no, on or off, 1 or 0")]
        [InlineData(ImportColumnType.Date, "2024-01-02 03:04", "a date is written 2026-01-22")]
        [InlineData(ImportColumnType.Timestamp, "2024-01-02 03:04:05+01:00", "datetime has no time zone, so the offset would be lost")]
        [InlineData(ImportColumnType.Timestamp, "2024-01-02 03:04:05.1234567", "a date and time is written 2026-01-22 15:19:01, with up to six digits of a second after a point")]
        [InlineData(ImportColumnType.TimestampTz, "2024-02-30 03:04:05Z", "with an offset it must be a date and time that the calendar has, in the years 1 to 9999")]
        [InlineData(ImportColumnType.TimestampTz, "0001-01-01 00:00:00+01", "with an offset it must be a date and time that the calendar has, in the years 1 to 9999")]
        [InlineData(ImportColumnType.TimestampTz, "9999-12-31 23:59:59-01", "with an offset it must be a date and time that the calendar has, in the years 1 to 9999")]
        [InlineData(ImportColumnType.Uuid, "6f9619ff8b86d011b42d00c04fc964ff", "a uuid is written like 6f9619ff-8b86-d011-b42d-00c04fc964ff")]
        [InlineData(ImportColumnType.Jsonb, "{\"a\":1", "it isn't valid JSON")]
        [InlineData(ImportColumnType.Jsonb, "", "it isn't valid JSON")]
        [InlineData(ImportColumnType.Jsonb, "{\"a\":1,\"a\":2}", "an object in it has two members with the same name, and MySQL keeps only one")]
        public void A_new_column_refuses(ImportColumnType type, string value, string problem) => Assert.Equal(new MySqlEditText(null, problem + Longtext), New(type).Read(value));

        [Fact]
        public void MariaDBs_new_json_keeps_the_text_but_must_be_JSON()
        {
            var column = New(ImportColumnType.Jsonb, isMariaDb: true);
            Assert.Equal("{\"a\":1,\"a\":1.50}", column.Read("{\"a\":1,\"a\":1.50}").Text);
            Assert.Equal("it isn't valid JSON" + Longtext, column.Read("x").Problem);
            Assert.Null(column.Question("{\"a\": 1e400}"));
        }

        [Fact]
        public void A_new_decimal_column_grows_with_its_values_and_keeps_those_before()
        {
            var column = New(ImportColumnType.Numeric);
            Assert.Equal("decimal(38,10)", column.NewType);
            column.Read("1.5");
            Assert.Equal("decimal(38,10)", column.NewType);
            column.Read("0.123456789012345");
            Assert.Equal("decimal(38,15)", column.NewType);
            column.Read("-" + new string('9', 40));
            Assert.Equal("decimal(55,15)", column.NewType);
            column.Read(new string('9', 50));
            Assert.Equal("decimal(65,15)", column.NewType);
            Assert.Equal("with this value the column needs more digits than a decimal can have (65, of them 30 after the point)" + Longtext, column.Read(new string('9', 51)).Problem);
            Assert.Equal("decimal(65,15)", column.NewType);

            // Without decimals the ten usual places make room for the digits before the point.
            column = New(ImportColumnType.Numeric);
            Assert.Equal(new string('9', 60) + ".00000", column.Read(new string('9', 60)).Text);
            Assert.Equal("decimal(65,5)", column.NewType);
            Assert.Equal("with this value the column needs more digits than a decimal can have (65, of them 30 after the point)" + Longtext, column.Read("0.123456").Problem);
        }

        [Theory]
        [InlineData("int", "007", "7")]
        [InlineData("tinyint(1)", "true", "1")]
        [InlineData("tinyint(1)", "5", "5")]
        [InlineData("bit(1)", "no", "0")]
        [InlineData("decimal(5,2)", "1.500", "1.50")]
        [InlineData("double", "1.5E-7", "1.5E-07")]
        [InlineData("timestamp", "2026-10-25 02:30:00+02:00", "2026-10-25 00:30:00")]
        [InlineData("timestamp", "2026-10-25 02:30:00", "2026-10-25 02:30:00")]
        [InlineData("date", "0000-00-00", "0000-00-00")]
        [InlineData("date", "2026-01-22 00:00:00", "2026-01-22")]
        [InlineData("date", "2026-01-22T00:00", "2026-01-22")]
        [InlineData("date", "2026-01-22T00:00:00.000", "2026-01-22")]
        [InlineData("time", "10:11:12", "10:11:12")]
        [InlineData("time", "9:05:00", "09:05:00")]
        [InlineData("time", "09:05", "09:05:00")]
        [InlineData("time", "-9:05", "-09:05:00")]
        [InlineData("time(3)", "9:05:00.250", "09:05:00.25")]
        [InlineData("time(3)", "12:00:00.1230000", "12:00:00.123")]
        [InlineData("time", "10:10:10.0000000", "10:10:10")]
        [InlineData("int", "+5", "5")]
        [InlineData("datetime", "2026-07-01 9:05", "2026-07-01 09:05:00")]
        [InlineData("date", "2026-07-01 0:00", "2026-07-01")]
        [InlineData("enum('a','B')", "B", "B")]
        [InlineData("binary(2)", "0x0aff", "0x0AFF")]
        [InlineData("varchar(5)", "a ", "a ")]
        public void An_existing_column_reads(string columnType, string value, string text) => Assert.Equal(new MySqlEditText(text, null), Existing(columnType).Read(value));

        [Theory]
        [InlineData("int", "true", "a whole number is written in digits, with a minus sign in front when it is negative")]
        [InlineData("int", "+-5", "a whole number is written in digits, with a minus sign in front when it is negative")]
        [InlineData("time(6)", "12:00:00.1234567", "a time is written 15:19:01, from -838:59:59 to 838:59:59, with up to six digits of a second after a point")]
        [InlineData("tinyint", "yes", "a whole number is written in digits, with a minus sign in front when it is negative")]
        [InlineData("decimal(5,2)", "1.505", "decimal keeps 2 decimal places, and the value has more")]
        [InlineData("datetime", "2026-01-22 10:00:00.5", "datetime keeps whole seconds, and the value has a fraction of a second")]
        [InlineData("datetime", "2026-01-22 10:00:00Z", "datetime has no time zone, so the offset would be lost")]
        [InlineData("date", "2026-01-22 10:00:00", "a date is written 2026-01-22")]
        [InlineData("date", "2026-01-22 00:00:00.000001", "a date is written 2026-01-22")]
        [InlineData("date", "2026-01-22T00:00:00Z", "a date is written 2026-01-22")]
        [InlineData("date", "2026-01-22 00:00:00+02:00", "a date is written 2026-01-22")]
        [InlineData("time", "9:5", "a time is written 15:19:01, from -838:59:59 to 838:59:59, with up to six digits of a second after a point")]
        [InlineData("time", "9:05.5", "a time is written 15:19:01, from -838:59:59 to 838:59:59, with up to six digits of a second after a point")]
        [InlineData("time", "9:05:00.5", "time keeps whole seconds, and the value has a fraction of a second")]
        [InlineData("enum('a','B')", "b", "it isn't one of the column's values, written exactly as they are defined")]
        [InlineData("enum('a','B')", "2", "it isn't one of the column's values, written exactly as they are defined")]
        [InlineData("binary(2)", "0x0a", "binary(2) takes exactly 2 bytes, and the value has 1")]
        [InlineData("char(5)", "a ", "char keeps no blanks at the end of a value")]
        [InlineData("varchar(2)", "ab ", "varchar would cut the white space at its end, because the value is too long")]
        public void An_existing_column_refuses(string columnType, string value, string problem) => Assert.Equal(new MySqlEditText(null, problem), Existing(columnType).Read(value));

        [Fact]
        public void An_empty_value_needs_a_column_that_takes_it()
        {
            Assert.Equal(default, Existing("int").Read(null));
            Assert.Equal("the column takes no NULL, and the file has no value here", Existing("int", nullable: false).Read(null).Problem);
            Assert.Equal(default, New(ImportColumnType.Integer).Read(null));
        }

        [Fact]
        public void MariaDBs_json_column_is_a_text_that_must_be_JSON()
        {
            var column = Existing("longtext", "utf8mb4", isMariaDb: true, line: "`c` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL CHECK (json_valid(`c`))");
            Assert.Equal("it isn't valid JSON", column.Read("x").Problem);
            Assert.Equal("[1, 1]", column.Read("[1, 1]").Text);
        }

        // Both servers refuse these, but without the row.
        [Theory]
        [InlineData(false, 100, "MySQL")]
        [InlineData(true, 31, "MariaDB")]
        public void JSON_has_no_more_levels_than_the_server_takes_and_no_half_characters(bool isMariaDb, int levels, string server)
        {
            var column = New(ImportColumnType.Jsonb, isMariaDb);
            string Nested(int count) => string.Concat(Enumerable.Repeat("[", count)) + string.Concat(Enumerable.Repeat("]", count));
            Assert.Equal(Nested(levels), column.Read(Nested(levels)).Text);
            Assert.Equal($"its JSON has more than {levels} levels, the most that {server} takes" + Longtext, column.Read(Nested(levels + 1)).Problem);
            Assert.Null(new MySqlImportColumn("c", ImportColumnType.Jsonb, isMariaDb, takesDeepJson: true).Read(Nested(levels + 1)).Problem);
            Assert.Null(column.Read("\"\\ud83d\\udc1e\"").Problem);
            Assert.Equal("it isn't valid JSON" + Longtext, column.Read("\"\\ud83d\"").Problem);
            Assert.Equal("it isn't valid JSON" + Longtext, column.Read("{\"\\udc1e\":1}").Problem);
        }

        [Fact]
        public void The_server_is_asked_about_each_character_of_another_character_set_once()
        {
            Assert.Null(Existing("varchar(9)").Question("ü"));
            var column = Existing("varchar(9)", "latin1");
            Assert.Equal(("CONVERT(CONVERT(CONVERT(@text USING utf8mb4) USING latin1) USING utf8mb4)", "aü"), column.Question("aaüa"));
            Assert.Equal("the column's character set, latin1, doesn't have one of its characters, or takes it for another one", column.Answered("aü", "a?"));
            Assert.Null(column.Answered("aü", "aü"));
            Assert.Null(column.Question("üa"));
            Assert.Equal("b", column.Question("abü")!.Value.Text);
            Assert.Null(column.Question(null));
        }

        [Fact]
        public void MySQL_is_asked_about_numbers_that_its_json_may_read_as_others()
        {
            var column = New(ImportColumnType.Jsonb);
            Assert.Null(column.Question("{\"a\": 1.5}"));
            var text = "[1.7976931348623157e308]";
            Assert.Equal(("CAST(CAST(CONVERT(@text USING utf8mb4) AS JSON) AS CHAR)", text), column.Question(text));
            Assert.Null(column.Answered(text, "[1.7976931348623157e308]"));
            Assert.Equal("MySQL's json would keep another number than one of these", column.Answered(text, "[1.7976931348623155e308]"));
            // What MySQL gives when the text has more bytes than max_allowed_packet.
            Assert.StartsWith("it is too long for the server to check", column.Answered(text, null));
            Assert.StartsWith("it is too long for the server to check", column.Answered(text, ""));
        }
    }
}

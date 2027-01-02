namespace MDBNavigator.Providers.Oracle.Tests
{
    // Which text a column takes. Every refusal is of a value that Oracle changes without an error (tried on Free 23 and XE 21, plan 2.21j).
    public class OracleEditValueTests
    {
        // type: as OracleTypeText writes it, as far as the tests need it.
        private static OracleEditColumn Column(string type)
        {
            var open = type.IndexOf('(');
            var close = type.IndexOf(')');
            var numbers = open < 0 ? [] : type[(open + 1)..close].Split(',').Select(n => int.Parse(n.Replace(" CHAR", ""), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            int? At(int i) => i < numbers.Length ? numbers[i] : null;
            var name = open < 0 ? type : type[..open] + type[(close + 1)..];
            var row = name switch
            {
                "NUMBER" => new OracleColumnRow { DataType = name, Precision = At(0), Scale = numbers.Length == 1 ? 0 : At(1) },
                "FLOAT" => new OracleColumnRow { DataType = name, Precision = At(0) ?? 126 },
                "CHAR" or "VARCHAR2" => new OracleColumnRow { DataType = name, CharLength = At(0) ?? 1, DataLength = type.Contains("CHAR)") ? (At(0) ?? 1) * 4 : At(0) ?? 1, CharUsed = type.Contains(" CHAR)") ? "C" : "B" },
                "NCHAR" or "NVARCHAR2" => new OracleColumnRow { DataType = name, CharLength = At(0) ?? 1, DataLength = (At(0) ?? 1) * 2, CharUsed = "C" },
                _ when name.StartsWith("TIMESTAMP", StringComparison.Ordinal) => new OracleColumnRow { DataType = type, Scale = At(0) ?? 6 },
                _ when name.StartsWith("INTERVAL DAY", StringComparison.Ordinal) => new OracleColumnRow { DataType = "INTERVAL DAY(2) TO SECOND(6)", Precision = 2, Scale = At(0) ?? 6 },
                _ when name.StartsWith("INTERVAL YEAR", StringComparison.Ordinal) => new OracleColumnRow { DataType = "INTERVAL YEAR(2) TO MONTH", Precision = 2 },
                _ => new OracleColumnRow { DataType = name },
            };
            return new(new OracleColumnRow { ColumnName = "C", DataType = row.DataType, Precision = row.Precision, Scale = row.Scale, CharLength = row.CharLength, DataLength = row.DataLength, CharUsed = row.CharUsed, Nullable = "Y" }, null);
        }

        [Theory]
        [InlineData("NUMBER", "007.50", "7.5")]
        [InlineData("NUMBER", "-.5", "-0.5")]
        [InlineData("NUMBER", "5.", "5")]
        [InlineData("NUMBER", "-0.0", "0")]
        [InlineData("NUMBER", "1.5E-7", "0.00000015")]
        [InlineData("NUMBER", "12e3", "12000")]
        [InlineData("NUMBER", "9999999999999999999999999999999999999999", "9999999999999999999999999999999999999999")]
        [InlineData("NUMBER(10,2)", "1.20", "1.2")]
        [InlineData("NUMBER(10,2)", "1.230000", "1.23")]
        [InlineData("NUMBER(5,-2)", "1200", "1200")]
        [InlineData("NUMBER(3,5)", "0.00123", "0.00123")]
        [InlineData("FLOAT(4)", "1.5", "1.5")]
        [InlineData("BINARY_FLOAT", "0.1", "0.1")]
        [InlineData("BINARY_FLOAT", "1e-45", "1E-45")]
        [InlineData("BINARY_FLOAT", "nan", "NaN")]
        [InlineData("BINARY_DOUBLE", "-INFINITY", "-Infinity")]
        [InlineData("BINARY_DOUBLE", "-0", "0")]
        [InlineData("BINARY_DOUBLE", "1.7976931348623157E308", "1.7976931348623157E+308")]
        [InlineData("BOOLEAN", "TRUE", "true")]
        [InlineData("DATE", "2026-01-05", "2026-01-05 00:00:00")]
        [InlineData("DATE", "-0044-03-15 12:00:00", "-0044-03-15 12:00:00")]
        [InlineData("DATE", "2026-01-05 10:00:00.000", "2026-01-05 10:00:00")]
        [InlineData("TIMESTAMP(3)", "2026-01-05 10:00:00.120000", "2026-01-05 10:00:00.12")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "2026-01-05 10:00:00 +2:00", "2026-01-05 10:00:00 +02:00")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "2026-01-05 10:00:00.5 Europe/Berlin", "2026-01-05 10:00:00.5 Europe/Berlin")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "9999-12-31 23:59:59 +00:00", "9999-12-31 23:59:59 +00:00")]
        [InlineData("INTERVAL DAY(2) TO SECOND(6)", "5 4:03:02.10", "+5 04:03:02.1")]
        [InlineData("INTERVAL DAY(2) TO SECOND(6)", "-00 00:00:00", "+0 00:00:00")]
        [InlineData("INTERVAL YEAR(2) TO MONTH", "-01-6", "-1-06")]
        [InlineData("VARCHAR2(3 CHAR)", "é😀x", "é😀x")]
        [InlineData("NVARCHAR2(3)", "é😀", "é😀")]
        [InlineData("CLOB", "x\0", "x\0")]
        [InlineData("JSON", " {\"a\": [1.0, true, null]} ", " {\"a\": [1.0, true, null]} ")]
        [InlineData("JSON", "[\"\\ud83d\\ude00\", 1e125, -1e-130]", "[\"\\ud83d\\ude00\", 1e125, -1e-130]")]
        public void A_value_the_column_keeps_is_taken(string type, string typed, string text) => Assert.Equal(new OracleEditText(text, null), OracleEditValue.Read(Column(type), typed));

        [Theory]
        [InlineData("NUMBER", "1,5")]
        [InlineData("NUMBER", "1 000")]
        [InlineData("NUMBER", "0x10")]
        [InlineData("NUMBER", ".")]
        [InlineData("NUMBER", "1e")]
        [InlineData("NUMBER", "NaN")]
        [InlineData("NUMBER", "5\n")]
        [InlineData("NUMBER", "1e126")]
        [InlineData("NUMBER", "1e-131")]
        [InlineData("NUMBER", "1.00000000000000000000000000000000000000001")]
        [InlineData("NUMBER(10,2)", "1.234")]
        [InlineData("NUMBER(10)", "1.5")]
        [InlineData("NUMBER(5,-2)", "1250")]
        [InlineData("FLOAT(4)", "1.25")]
        [InlineData("BINARY_FLOAT", "0.123456789")]
        [InlineData("BINARY_FLOAT", "1e39")]
        [InlineData("BINARY_FLOAT", "1e-50")]
        [InlineData("BINARY_DOUBLE", "0.1234567890123456789")]
        [InlineData("BOOLEAN", "1")]
        [InlineData("DATE", "05.01.2026")]
        [InlineData("DATE", "2026-01-05T10:00:00")]
        [InlineData("DATE", "2026-01-05 10:00:00.5")]
        [InlineData("DATE", "1582-10-05")]
        [InlineData("DATE", "1582-10-14 12:00:00")]
        [InlineData("DATE", "2026-01-05 10:00:00 +02:00")]
        [InlineData("TIMESTAMP(3)", "2026-01-05 10:00:00.1234")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "2026-01-05 10:00:00")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "2026-01-05 10:00:00 +14:01")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "2026-01-05 10:00:00 -13:00")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "9999-12-31 23:59:59 -01:00")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "0001-01-01 00:00:00 +01:00")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "2026-01-05 10:00:00 'x'")]
        [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", "2026-01-05 10:00:00 +02:00")]
        [InlineData("INTERVAL DAY(2) TO SECOND(6)", "05:04:03")]
        [InlineData("INTERVAL DAY(2) TO SECOND(6)", "1 00:00:00.1234567")]
        [InlineData("INTERVAL YEAR(2) TO MONTH", "1")]
        [InlineData("VARCHAR2(3 CHAR)", "abcd")]
        [InlineData("VARCHAR2(3)", "abcd")]
        [InlineData("NVARCHAR2(3)", "😀😀")]
        [InlineData("JSON", "{a: 1}")]
        [InlineData("JSON", "[1,]")]
        [InlineData("JSON", "")]
        [InlineData("JSON", "[1.00000000000000000000000000000000000000001]")]
        [InlineData("JSON", "1e200")]
        [InlineData("JSON", "[1e99999999999]")]
        [InlineData("JSON", "[1e-131]")]
        [InlineData("JSON", "\"\\ud800\"")]
        [InlineData("JSON", "{\"\\udc00x\": 1}")]
        public void A_value_the_server_would_change_is_refused_and_not_repeated(string type, string typed)
        {
            var (text, problem) = OracleEditValue.Read(Column(type), typed);

            Assert.Null(text);
            Assert.False(string.IsNullOrWhiteSpace(problem));
            Assert.False(problem.EndsWith('.'));
        }

        // No InlineData: an attribute can't hold one.
        [Fact]
        public void Half_of_a_character_is_refused() => Assert.Contains("half of a character", OracleEditValue.Read(Column("CLOB"), "a" + '\ud83d').Problem);

        // minutes: the offset that the region has at that moment, from the server.
        [Theory]
        [InlineData("2026-06-01 12:00:00.0 Europe/Berlin", 120, false, null)]
        [InlineData("2026-10-25 02:30:00.0 Europe/Berlin", 60, true, "comes twice")]
        [InlineData("1850-06-01 12:00:00.0 America/Juneau", 902, false, "between -12:59 and +14:00")]
        [InlineData("1840-06-01 12:00:00.5 Asia/Manila", -956, false, "between -12:59 and +14:00")]
        [InlineData("9999-12-31 23:59:59.0 America/New_York", -300, false, "outside the years 1 to 9999")]
        public void A_moment_in_a_region_is_taken_when_it_is_one_and_can_be_read_again(string moment, int minutes, bool isTwice, string? problem)
            => Assert.Contains(problem ?? "", OracleEditValue.RegionProblem(moment, minutes, isTwice) ?? (problem is null ? "" : "no problem"));

        // What the server holds can be a value that isn't taken when it is typed.
        [Theory]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "2026-10-25 02:30:00 Europe/Berlin")]
        [InlineData("NUMBER(10,2)", "1.234")]
        [InlineData("VARCHAR2(3)", "abcd")]
        public void A_loaded_value_is_never_refused(string type, string loaded) => Assert.Equal(loaded, OracleEditValue.Read(Column(type), loaded, isLoaded: true).Text);

        private static string Equal(string type, string canonical) => OracleEditValue.Equal(Column(type), canonical, text => $"<{text}>");

        [Fact]
        public void A_loaded_value_is_compared_exactly()
        {
            Assert.Equal("C = <1.5>", Equal("NUMBER", "1.5"));
            Assert.Equal("C = TO_BINARY_FLOAT(<0.1>)", Equal("BINARY_FLOAT", "0.1"));
            Assert.Equal("C = <a>", Equal("VARCHAR2(3)", "a"));
            Assert.Equal("C = TO_DATE(<2026-01-05 00:00:00>, 'SYYYY-MM-DD HH24:MI:SS')", Equal("DATE", "2026-01-05 00:00:00"));
            Assert.Equal("C = TO_TIMESTAMP_TZ(<2026-01-05 00:00:00.0 +00:00>, 'SYYYY-MM-DD HH24:MI:SS.FF9 TZR')", Equal("TIMESTAMP(6) WITH LOCAL TIME ZONE", "2026-01-05 00:00:00"));
            Assert.Equal("UPPER(TO_CHAR(C, 'SYYYY-MM-DD HH24:MI:SS.FF9 TZR')) = < 2026-01-05 00:00:00.500000000 EUROPE/BERLIN>", Equal("TIMESTAMP(6) WITH TIME ZONE", "2026-01-05 00:00:00.5 Europe/Berlin"));
            Assert.Equal("UPPER(TO_CHAR(C, 'SYYYY-MM-DD HH24:MI:SS.FF9 TZR')) = <-0044-01-05 00:00:00.000000000 +00:00>", Equal("TIMESTAMP(6) WITH TIME ZONE", "-0044-01-05 00:00:00 +00:00"));
            Assert.Equal("SYS.DBMS_LOB.COMPARE(C, <a>) = 0", Equal("CLOB", "a"));
            Assert.Equal("SYS.DBMS_LOB.GETLENGTH(C) = 0", Equal("CLOB", ""));
            Assert.Equal("SYS.DBMS_LOB.COMPARE(JSON_SERIALIZE(C RETURNING CLOB), <{}>) = 0", Equal("JSON", "{}"));
        }

        // Free keeps such a moment, and no row with it can be read again; XE stores the next day without an error.
        [Theory]
        [InlineData("-4712-01-01 00:00:00 Europe/Berlin")]
        [InlineData("-4712-01-01 12:00:00 +00:00")]
        public void The_calendar_s_first_day_is_refused_with_a_time_zone(string typed)
        {
            Assert.Equal("1 January -4712, the calendar's first day, can't be saved with a time zone", OracleEditValue.Read(Column("TIMESTAMP(6) WITH TIME ZONE"), typed).Problem);
            Assert.Null(OracleEditValue.Read(Column("TIMESTAMP(6) WITH TIME ZONE"), typed.Replace("-01-01 ", "-01-02 ")).Problem);
            Assert.Null(OracleEditValue.Read(Column("DATE"), "-4712-01-01").Problem);
        }

        // Only these leave the refusal to the change itself; after a time limit (1013) the time that comes twice would be saved unchecked.
        [Theory]
        [InlineData(1878, true)]
        [InlineData(1882, true)]
        [InlineData(1839, true)]
        [InlineData(1013, false)]
        [InlineData(604, false)]
        public void Only_an_error_about_the_moment_is_one_that_the_change_gets_too(int number, bool isAboutTheMoment)
            => Assert.Equal(isAboutTheMoment, OracleEditValue.IsAboutTheMoment(number));

        // Otherwise the server reads the minus sign as a separator.
        [Theory]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "2026-01-05 10:00:00 -05:00", "2026-01-05 10:00:00.0 -05:00")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "-0044-01-05 10:00:00 Europe/Berlin", "-0044-01-05 10:00:00.0 Europe/Berlin")]
        [InlineData("TIMESTAMP(6) WITH TIME ZONE", "2026-01-05 10:00:00.5 -05:00", "2026-01-05 10:00:00.5 -05:00")]
        [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", "2026-01-05 10:00:00", "2026-01-05 10:00:00.0 +00:00")]
        [InlineData("TIMESTAMP(6)", "2026-01-05 10:00:00", "2026-01-05 10:00:00.0")]
        [InlineData("DATE", "2026-01-05 10:00:00", "2026-01-05 10:00:00")]
        public void A_time_is_sent_with_a_fraction(string type, string canonical, string sent) => Assert.Equal(sent, OracleEditValue.Sent(Column(type), canonical));

        [Fact]
        public void A_collation_that_calls_two_texts_equal_gets_a_second_condition()
        {
            var column = new OracleEditColumn(new OracleColumnRow { ColumnName = "C", DataType = "VARCHAR2", CharLength = 9, DataLength = 9, Collation = "BINARY_CI" }, null);
            Assert.Equal("C = <a> AND C COLLATE BINARY = <a>", OracleEditValue.Equal(column, "a", text => $"<{text}>"));
        }
    }
}

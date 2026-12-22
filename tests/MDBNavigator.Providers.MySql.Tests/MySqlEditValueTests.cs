namespace MDBNavigator.Providers.MySql.Tests
{
    // Which texts a column takes, in which form they are shown, and how they are written and compared.
    // Every refusal is a value the servers change without an error (measured on MySQL 8.4 and MariaDB 11.8).
    public class MySqlEditValueTests
    {
        internal static MySqlEditColumn Column(string dataType, string? columnType = null, long? scale = null, long? precision = null,
            string? characterSet = null, bool isMariaDb = false, string extra = "", long? maxLength = null, long? octetLength = null)
            => new(new MySqlEditColumnRow
            {
                Name = "c", DataType = dataType, ColumnType = columnType ?? dataType, CharacterSet = characterSet,
                NumericScale = scale, DateTimePrecision = precision, Extra = extra, IsNullable = true, MaxLength = maxLength, OctetLength = octetLength
            }, null, isMariaDb);

        private static string? Shown(MySqlEditColumn column, string text) => MySqlEditValue.Read(column, text).Text;

        private static string Problem(MySqlEditColumn column, string text)
        {
            var read = MySqlEditValue.Read(column, text);
            Assert.Null(read.Text);
            return read.Problem!;
        }

        [Theory]
        [InlineData("12", "12")]
        [InlineData("-012", "-12")]
        [InlineData("-0", "0")]
        [InlineData("18446744073709551615", "18446744073709551615")]
        public void A_whole_number_is_digits(string typed, string shown) => Assert.Equal(shown, Shown(Column("bigint"), typed));

        [Theory]
        [InlineData("12.5")]
        [InlineData("1e3")]
        [InlineData(" 12")]
        [InlineData("")]
        [InlineData("0x10")]
        [InlineData("+1")]
        public void A_whole_number_the_server_would_round_or_read_otherwise_is_refused(string typed)
            => Assert.Contains("whole number", Problem(Column("int"), typed));

        [Fact]
        public void A_bit_is_its_number_without_a_sign()
        {
            Assert.Equal("5", Shown(Column("bit", "bit(8)"), "5"));
            Assert.Contains("bit value", Problem(Column("bit", "bit(8)"), "-1"));
        }

        [Theory]
        [InlineData("1.5", "1.50")]
        [InlineData("-1.230", "-1.23")]
        [InlineData(".5", "0.50")]
        [InlineData("7", "7.00")]
        [InlineData("-0.00", "0.00")]
        public void A_decimal_has_its_columns_places(string typed, string shown) => Assert.Equal(shown, Shown(Column("decimal", "decimal(10,2)", scale: 2), typed));

        [Fact]
        public void Decimal_places_the_server_would_round_away_are_refused()
        {
            Assert.Equal("decimal keeps 2 decimal places, and the value has more", Problem(Column("decimal", "decimal(10,2)", scale: 2), "1.234"));
            Assert.Equal("decimal keeps no decimal places, and the value has some", Problem(Column("decimal", "decimal(10,0)", scale: 0), "1.5"));
            Assert.Contains("without thousands separators", Problem(Column("decimal", scale: 2), "1e2"));
        }

        [Theory]
        [InlineData("float", "0.1", "0.1")]
        [InlineData("float", "1E+20", "1E+20")]
        [InlineData("float", "100000000000000000000", "1E+20")]
        [InlineData("float", "-1.5e-3", "-0.0015")]
        [InlineData("double", "0.30000000000000004", "0.30000000000000004")]
        [InlineData("double", "5E-324", "5E-324")]
        [InlineData("double", "-0", "-0")]
        public void A_float_is_the_shortest_text_of_the_same_number(string type, string typed, string shown) => Assert.Equal(shown, Shown(Column(type), typed));

        [Fact]
        public void Digits_a_float_does_not_keep_are_refused()
        {
            Assert.Equal("float keeps about 7 significant digits, and the value has more", Problem(Column("float"), "0.123456789"));
            Assert.StartsWith("double keeps about 16 significant digits", Problem(Column("double"), "0.1000000000000000055511151231257827"));
            Assert.Equal("it is too large for float", Problem(Column("float"), "1e39"));
            Assert.Equal("it is too close to 0 for double", Problem(Column("double"), "1e-400"));
            Assert.Equal("float keeps 4 decimal places, and the value has more", Problem(Column("float", "float(7,4)", scale: 4), "1.23456"));
        }

        [Theory]
        [InlineData("2026", "2026")]
        [InlineData("0", "0")]
        [InlineData("0000", "0")]
        public void A_year_has_four_digits_or_is_0(string typed, string shown) => Assert.Equal(shown, Shown(Column("year"), typed));

        // '26' is 2026 and '0' would be 2000 as a text; the server takes 0 as a number only.
        [Theory]
        [InlineData("26")]
        [InlineData("00")]
        public void A_short_year_is_refused(string typed) => Assert.Equal("a year is written with four digits, or 0", Problem(Column("year"), typed));

        [Theory]
        [InlineData("date", 0L, "2026-01-05", "2026-01-05")]
        [InlineData("date", 0L, "0000-00-00", "0000-00-00")]
        [InlineData("datetime", 3L, "2026-01-05", "2026-01-05 00:00:00")]
        [InlineData("datetime", 3L, "2026-01-05 10:00:00.780", "2026-01-05 10:00:00.78")]
        [InlineData("datetime", 0L, "2026-01-05 10:00:00.000", "2026-01-05 10:00:00")]
        [InlineData("timestamp", 6L, "2026-01-05 10:00:00.000001", "2026-01-05 10:00:00.000001")]
        [InlineData("time", 2L, "-838:59:59", "-838:59:59")]
        [InlineData("time", 2L, "001:02:03.50", "01:02:03.5")]
        [InlineData("time", 0L, "-00:00:00", "00:00:00")]
        public void Dates_and_times_are_written_as_the_grid_shows_them(string type, long precision, string typed, string shown)
            => Assert.Equal(shown, Shown(Column(type, precision: precision), typed));

        [Fact]
        public void Fractions_the_server_would_round_or_cut_are_refused()
        {
            Assert.Equal("datetime keeps whole seconds, and the value has a fraction of a second", Problem(Column("datetime", precision: 0), "2026-01-05 10:00:00.6"));
            Assert.Equal("time(2) keeps 2 digits of a second, and the value has more", Problem(Column("time", precision: 2), "10:00:00.125"));
            Assert.Contains("2026-01-22", Problem(Column("date"), "2026-01-05 10:00:00"));
            Assert.Contains("2026-01-22", Problem(Column("date"), "2026-1-5"));
            Assert.Contains("838:59:59", Problem(Column("time"), "1:00:00"));
        }

        [Fact]
        public void An_enum_takes_its_members_exactly()
        {
            var column = Column("enum", "enum('a','B','c''d','e\\\\f')");
            Assert.Equal("c'd", Shown(column, "c'd"));
            Assert.Equal("e\\f", Shown(column, "e\\f"));
            // The server would take 'A' as 'a', 'b' as 'B' and '2' as the second member.
            Assert.Contains("one of the column's values", Problem(column, "A"));
            Assert.Contains("one of the column's values", Problem(column, "b"));
            Assert.Contains("one of the column's values", Problem(column, "2"));
        }

        [Fact]
        public void A_set_is_its_members_in_their_order_each_once()
        {
            var column = Column("set", "set('x','y','z')");
            Assert.Equal("x,z", Shown(column, "z,x,z"));
            Assert.Equal("", Shown(column, ""));
            Assert.Contains("with commas between them", Problem(column, "X"));
            Assert.Contains("with commas between them", Problem(column, "x, y"));
        }

        [Fact]
        public void Binary_is_hex()
        {
            Assert.Equal("0x00FF", Shown(Column("varbinary"), "0x00ff"));
            Assert.Equal("0x", Shown(Column("varbinary"), "0x"));
            Assert.Contains("0x and two hex digits", Problem(Column("varbinary"), "0x0"));
        }

        [Fact]
        public void A_text_is_taken_as_it_is_but_not_half_a_character()
        {
            Assert.Equal(" a\0\\'\r\n😀 ", Shown(Column("varchar"), " a\0\\'\r\n😀 "));
            Assert.Equal("it has half of a character (a lone UTF-16 surrogate)", Problem(Column("text"), "a\ud800"));
        }

        // .NET's $ also matches before a line break at the end, which the cell's dialog can leave there.
        [Theory]
        [InlineData("int", "12\n")]
        [InlineData("bit", "1\n")]
        [InlineData("decimal", "1\n")]
        [InlineData("double", "1.5\n")]
        [InlineData("year", "2026\n")]
        [InlineData("date", "2026-01-22\n")]
        [InlineData("datetime", "2026-01-22 10:00:00\n")]
        [InlineData("time", "10:00:00\n")]
        [InlineData("varbinary", "0x00\n")]
        public void A_line_break_at_the_end_is_refused(string type, string typed) => Assert.Contains("written", Problem(Column(type), typed));

        // More than 81 digits are the largest decimal to the server, not an error.
        [Fact]
        public void More_digits_than_a_decimal_can_have_are_refused()
        {
            Assert.Equal(new string('9', 65), Shown(Column("decimal", "decimal(65,0)", scale: 0), "0" + new string('9', 65)));
            Assert.Equal("it has more digits than decimal has room for", Problem(Column("decimal", "decimal(65,0)", scale: 0), "1" + new string('0', 90)));
            Assert.Equal("it has more digits than decimal has room for", Problem(Column("decimal", "decimal(10,2)", scale: 2), new string('1', 64)));
        }

        [Fact]
        public void White_space_the_server_would_cut_is_refused()
        {
            Assert.Equal("char keeps no blanks at the end of a value", Problem(Column("char", "char(5)", maxLength: 5), "ab "));
            Assert.Equal("ab\t", Shown(Column("char", "char(5)", maxLength: 5), "ab\t"));
            Assert.Equal("ab ", Shown(Column("varchar", "varchar(3)", maxLength: 3), "ab "));
            Assert.Contains("would cut the white space", Problem(Column("varchar", "varchar(3)", maxLength: 3), "ab  "));
            Assert.Contains("would cut the white space", Problem(Column("varchar", "varchar(3)", maxLength: 3), "abc\t"));
            // Characters, not UTF-16 halves.
            Assert.Equal("😀😀 ", Shown(Column("varchar", "varchar(3)", maxLength: 3), "😀😀 "));
            // Bytes for the text types.
            Assert.Equal(new string('é', 127) + " ", Shown(Column("tinytext", maxLength: 255, characterSet: "utf8mb4"), new string('é', 127) + " "));
            Assert.Contains("would cut the white space", Problem(Column("tinytext", maxLength: 255, characterSet: "utf8mb4"), new string('é', 127) + "  "));
            Assert.Equal(new string('é', 254) + " ", Shown(Column("tinytext", maxLength: 255, characterSet: "latin1"), new string('é', 254) + " "));
            Assert.Equal(new string('é', 126) + " ", Shown(Column("tinytext", maxLength: 255, characterSet: "utf16"), new string('é', 126) + " "));
            Assert.Contains("would cut the white space", Problem(Column("tinytext", maxLength: 255, characterSet: "utf16"), new string('é', 127) + " "));
            Assert.Contains("would cut the white space", Problem(Column("tinytext", maxLength: 255, characterSet: "ujis"), new string('é', 85) + " "));
        }

        // As the catalog has a tinytext in these character sets: room for 127 or 63 characters, but 255 bytes.
        [Theory]
        [InlineData("ucs2", 127, 126)]
        [InlineData("utf16", 127, 126)]
        [InlineData("utf32", 63, 62)]
        public void A_text_type_has_room_for_bytes(string characterSet, long characters, int fits)
        {
            var column = Column("tinytext", characterSet: characterSet, maxLength: characters, octetLength: 255);

            Assert.Equal(new string('a', fits) + " ", Shown(column, new string('a', fits) + " "));
            Assert.Contains("would cut the white space", Problem(column, new string('a', fits + 1) + " "));
            // char and varchar have room for characters.
            Assert.Contains("would cut the white space", Problem(Column("varchar", characterSet: characterSet, maxLength: 3, octetLength: 12), "abc "));
        }

        [Theory]
        [InlineData("{\"a\": [1, 1.5, -2e3, 18446744073709551615, 0.1], \"b\": {\"a\": null}}", null)]
        [InlineData("18446744073709551616", "more digits")]
        [InlineData("[0.12345678901234567890]", "more digits")]
        [InlineData("1e400", "more digits")]
        [InlineData("0e99999999999", "more digits")]
        [InlineData("{\"x\": {\"a\": 1, \"\\u0061\": 2}}", "the same name")]
        [InlineData("{not json", null)]
        [InlineData("", null)]
        public void Json_that_MySQL_would_change_is_refused(string json, string? problem)
        {
            var read = MySqlEditValue.Read(Column("json"), json);
            Assert.Equal(problem is null ? json : null, read.Text);
            Assert.Contains(problem ?? "", read.Problem ?? "");
        }

        // Measured on MySQL 8.4: which of these an UPDATE leaves as they are.
        [Theory]
        [InlineData("{\"a\": 1}", "{\"a\": 1.0}", true)]
        [InlineData("{\"a\": 1.0}", "{\"a\": 1}", true)]
        [InlineData("0.0", "-0.0", true)]
        [InlineData("{\"a\": 1, \"b\": [2, 100]}", "{\"b\": [2, 1e2], \"a\": 1}", true)]
        [InlineData("{\"a\": 1}", "{\"a\": 2}", false)]
        [InlineData("9007199254740993", "9007199254740992.0", false)]
        [InlineData("{\"a\": 1, \"b\": 2}", "{\"b\":2,\"a\":1}", false)]
        [InlineData("1.0", "1.00", false)]
        [InlineData("[1, 2]", "[1.0]", false)]
        [InlineData("1", "\"1\"", false)]
        [InlineData("1", "not json", false)]
        public void Json_that_is_equal_to_MySQL_but_written_differently_is_found(string loaded, string typed, bool isSkipped)
            => Assert.Equal(isSkipped, MySqlEditValue.IsSkippedJson(loaded, typed));

        [Fact]
        public void Only_free_texts_go_as_parameters()
        {
            Assert.True(MySqlEditValue.IsFreeText(MySqlEditKind.Text));
            Assert.True(MySqlEditValue.IsFreeText(MySqlEditKind.Json));
            Assert.True(MySqlEditValue.IsFreeText(MySqlEditKind.Typed));
            Assert.False(MySqlEditValue.IsFreeText(MySqlEditKind.Decimal));
            Assert.False(MySqlEditValue.IsFreeText(MySqlEditKind.DateTime));
        }

        [Theory]
        [InlineData("float", "0.1", "0.10000000149011612E0")]
        [InlineData("float", "1E+20", "1.0000000200408773E+20")]
        [InlineData("double", "0.30000000000000004", "0.30000000000000004E0")]
        [InlineData("double", "5E-324", "5E-324")]
        [InlineData("decimal", "-1.50", "-1.50")]
        [InlineData("datetime", "2026-01-05 10:00:00.78", "'2026-01-05 10:00:00.78'")]
        [InlineData("varbinary", "0x00FF", "X'00FF'")]
        [InlineData("year", "0", "0")]
        public void Checked_values_are_written_into_the_SQL(string type, string shown, string sql)
            => Assert.Equal(sql, MySqlEditValue.Inline(Column(type, scale: 2, precision: 2), shown));

        [Fact]
        public void A_text_is_compared_byte_by_byte_in_its_columns_character_set()
        {
            Assert.Equal("CAST(`c` AS BINARY) = CAST(CONVERT(@p0 USING latin1) AS BINARY)",
                MySqlEditValue.Equal(Column("varchar", characterSet: "latin1"), "@p0", "a", key: false));
            Assert.Equal("`c` = @p0 AND CAST(`c` AS BINARY) = CAST(CONVERT(@p0 USING utf8mb4) AS BINARY)",
                MySqlEditValue.Equal(Column("varchar", characterSet: "utf8mb4"), "@p0", "a", key: true));
        }

        [Fact]
        public void A_strange_character_set_name_is_not_written()
            => Assert.Contains("USING utf8mb4", MySqlEditValue.Equal(Column("varchar", characterSet: "x) OR (1"), "@p0", "a", key: false));

        [Fact]
        public void Json_and_zero_dates_are_compared_by_their_text()
        {
            Assert.Equal("CAST(CAST(`c` AS CHAR CHARACTER SET utf8mb4) AS BINARY) = CAST(CONVERT(@p0 USING utf8mb4) AS BINARY)",
                MySqlEditValue.Equal(Column("json"), "@p0", "{}", key: false));
            Assert.Equal("CAST(`c` AS CHAR) = '0000-00-00'", MySqlEditValue.Equal(Column("date"), "'0000-00-00'", "0000-00-00", key: true));
            Assert.Equal("CAST(`c` AS CHAR) = '2026-00-05 10:00:00.500'",
                MySqlEditValue.Equal(Column("datetime", precision: 3), "'2026-00-05 10:00:00.5'", "2026-00-05 10:00:00.5", key: false));
            Assert.Equal("`c` = '2026-01-05'", MySqlEditValue.Equal(Column("date"), "'2026-01-05'", "2026-01-05", key: false));
        }

        // Stored with ALLOW_INVALID_DATES: comparing such a date as a date is error 1292.
        [Theory]
        [InlineData("date", "2026-02-31", true)]
        [InlineData("date", "2026-02-29", true)]
        [InlineData("date", "2028-02-29", false)]
        [InlineData("date", "2026-13-01", true)]
        [InlineData("datetime", "2026-04-31 10:00:00", true)]
        [InlineData("datetime", "0000-01-01 00:00:00", true)]
        [InlineData("datetime", "2026-04-30 10:00:00", false)]
        public void A_date_the_calendar_does_not_have_is_compared_by_its_text(string type, string shown, bool byText)
            => Assert.Equal(byText ? $"CAST(`c` AS CHAR) = '{shown}'" : $"`c` = '{shown}'",
                MySqlEditValue.Equal(Column(type, precision: 0), "'" + shown + "'", shown, key: true));

        // The server rounds a double(M,D) in its own way, so the shown value isn't equal to it as a double: compared as the text the
        // server sends, read back. As a key too, without the plain comparison.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_double_with_fixed_decimals_is_compared_by_its_text(bool key)
            => Assert.Equal("CAST(`c` AS CHAR) + 0E0 = 1.61E0", MySqlEditValue.Equal(Column("double", scale: 2), "1.61E0", "1.61", key));

        // Without (M,D) the server doesn't round, and a float is read and written as it is.
        [Theory]
        [InlineData("double", null)]
        [InlineData("float", null)]
        [InlineData("float", 2L)]
        public void Other_floating_point_values_are_compared_as_they_are(string type, long? places)
            => Assert.Equal("`c` = 1E0", MySqlEditValue.Equal(Column(type, scale: places), "1E0", "1", key: false));
    }
}

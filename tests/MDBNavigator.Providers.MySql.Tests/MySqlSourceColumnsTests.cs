using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.MySql.Tests
{
    // MySQL's and MariaDB's types as shared types. The rows are the catalog's, as the two servers give them; that real values fit is in
    // the API tests (MySqlTransferReaderTests).
    public class MySqlSourceColumnsTests
    {
        private static MySqlSourceColumnRow Row(string type, long? maxLength = null, long? precision = null, long? scale = null, long? fraction = null, string? set = null,
            string extra = "", string? defaultValue = null, bool isJson = false, int? key = null, string privileges = "select,insert") => new()
        {
            Name = "c`1", DataType = type.Split(' ', '(')[0], ColumnType = type, MaxLength = maxLength, Precision = precision, Scale = scale, DateTimePrecision = fraction, CharacterSet = set,
            Extra = extra, ColumnDefault = defaultValue, IsJsonText = isJson, KeyPosition = key, Privileges = privileges, IsNullable = true
        };

        private static MySqlSourceColumn Column(MySqlSourceColumnRow row, bool isMariaDb = false) => Assert.IsType<MySqlSourceColumn>(MySqlSourceColumns.Column(row, isMariaDb));

        private static string[] Remarks(MySqlSourceColumn column) => [.. column.Shared.Remarks.Select(remark => $"{remark.Weight}: {remark.Text}")];

        [Theory]
        [InlineData("tinyint(1)", "Int16")]
        [InlineData("tinyint unsigned", "Int16")]
        [InlineData("smallint", "Int16")]
        [InlineData("smallint unsigned", "Int32")]
        [InlineData("mediumint", "Int32")]
        [InlineData("mediumint unsigned", "Int32")]
        [InlineData("int(11)", "Int32")]
        [InlineData("int(10) unsigned", "Int64")]
        [InlineData("bigint", "Int64")]
        [InlineData("bigint(20) unsigned zerofill", "Decimal(20,0)")]
        [InlineData("year", "Int16")]
        [InlineData("date", "Date")]
        [InlineData("json", "Json")]
        [InlineData("uuid", "Uuid")]
        [InlineData("float", "Float32")]
        [InlineData("double", "Float64")]
        public void A_type_without_limits(string type, string expected)
        {
            var column = Column(Row(type));

            Assert.Equal(expected, column.Shared.Type.ToString());
            Assert.Equal(type, column.Shared.SourceType);
            Assert.False(column.Shared.IsAsText);
        }

        [Theory]
        [InlineData("decimal(65,30)", null, 65, 30, null, "Decimal(65,30)")]
        [InlineData("decimal(5,0)", null, 5, 0, null, "Decimal(5,0)")]
        [InlineData("bit(1)", null, 1, null, null, "Int16")]
        [InlineData("bit(15)", null, 15, null, null, "Int16")]
        [InlineData("bit(16)", null, 16, null, null, "Int32")]
        [InlineData("bit(32)", null, 32, null, null, "Int64")]
        [InlineData("bit(63)", null, 63, null, null, "Int64")]
        [InlineData("bit(64)", null, 64, null, null, "Decimal(20,0)")]
        [InlineData("datetime(3)", null, null, null, 3, "DateTime(3)")]
        [InlineData("timestamp", null, null, null, 0, "Instant(0)")]
        [InlineData("time(6)", null, null, null, 6, "Time(6)")]
        [InlineData("char(4)", 4L, null, null, null, "Text(4)")]
        [InlineData("varchar(0)", 0L, null, null, null, "Text(0)")]
        // The catalog counts a tinytext's bytes, or its characters: neither says how many fit.
        [InlineData("tinytext", 63L, null, null, null, "Text(255)")]
        [InlineData("text", 65535L, null, null, null, "Text")]
        [InlineData("longtext", 4294967295L, null, null, null, "Text")]
        [InlineData("binary(16)", 16L, null, null, null, "Binary(16)")]
        [InlineData("tinyblob", 255L, null, null, null, "Binary(255)")]
        [InlineData("longblob", 4294967295L, null, null, null, "Binary")]
        public void A_type_with_its_limits(string type, long? maxLength, int? precision, int? scale, int? fraction, string expected)
            => Assert.Equal(expected, Column(Row(type, maxLength, precision, scale, fraction)).Shared.Type.ToString());

        [Theory]
        [InlineData("enum('a','bc')", 2L, "Text(2)")]
        [InlineData("set('a','bc')", 4L, "Text(4)")]
        [InlineData("inet4", null, "Text(15)")]
        [InlineData("inet6", null, "Text(39)")]
        [InlineData("vector(3)", 12L, "Text")]
        [InlineData("point", null, "Text")]
        [InlineData("geomcollection", null, "Text")]
        public void These_go_as_text(string type, long? maxLength, string expected)
        {
            foreach (var isMariaDb in new[] { false, true })
            {
                var column = Column(Row(type, maxLength), isMariaDb).Shared;
                Assert.Equal((expected, true), (column.Type.ToString(), column.IsAsText));
            }
        }

        [Fact]
        public void A_type_that_the_app_does_not_know_is_no_column()
            => Assert.Null(MySqlSourceColumns.Column(Row("xmltype"), true));

        [Fact]
        public void The_type_is_shown_as_the_source_names_it()
        {
            Assert.Equal("json", Column(Row("longtext", isJson: true), true).Shared.SourceType);
            Assert.Equal("varchar(100)", Column(Row("varchar(100) /*M!100301 COMPRESSED*/", 100), true).Shared.SourceType);
            Assert.Equal("enum(…)", Column(Row($"enum('{new string('x', 60)}')", 60)).Shared.SourceType);
            // The words in an enum's texts say nothing about the column.
            var members = Column(Row("enum('zerofill','a /*b')", 8, set: "utf8mb4")).Shared;
            Assert.Equal(("enum('zerofill','a /*b')", 0), (members.SourceType, members.Remarks.Count));
        }

        [Theory]
        [InlineData("date", null, false, "a date isn't in the calendar (0000-00-00 or 2024-02-31)")]
        [InlineData("datetime", null, false, "a date isn't in the calendar (0000-00-00 or 2024-02-31)")]
        [InlineData("timestamp", null, false, "a date is 0000-00-00 00:00:00")]
        [InlineData("time", null, false, "a time is negative, or 24 hours or more")]
        [InlineData("text", "utf8mb4", true, null)]
        [InlineData("text", "utf8mb3", false, null)]
        [InlineData("text", "utf8mb3", true, "a text has half of a character (a surrogate without its pair)")]
        [InlineData("text", "utf8", true, "a text has half of a character (a surrogate without its pair)")]
        [InlineData("text", "ucs2", false, "a text has half of a character (a surrogate without its pair)")]
        [InlineData("text", "latin1", false, null)]
        [InlineData("text", "gb18030", false, null)]
        [InlineData("text", "cp1250", false, "a text has bytes that are no character of its character set")]
        [InlineData("enum('a')", "sjis", false, "a text has bytes that are no character of its character set")]
        [InlineData("point", null, false, "a geometry has a coordinate that is no number (NaN or infinity)")]
        [InlineData("point", null, true, "a geometry has a coordinate that is no number (NaN or infinity), or if a geometry has a part without points")]
        [InlineData("int", null, false, null)]
        public void A_type_with_values_that_stop_the_copy_says_so(string type, string? set, bool isMariaDb, string? expected)
            => Assert.Equal(expected, Column(Row(type, 1, set: set), isMariaDb).Shared.StopsIf);

        [Fact]
        public void MariaDBs_json_can_have_both_problems()
            => Assert.Equal("a text has half of a character (a surrogate without its pair), or if a text isn't valid JSON (the server's own check lets a few through, such as 1.)",
                Column(Row("longtext", set: "utf8mb3", isJson: true), true).Shared.StopsIf);

        [Fact]
        public void What_a_type_loses_is_said()
        {
            Assert.Equal(["Fact: The blanks that fill up a char are left out."], Remarks(Column(Row("char(4)", 4))));
            Assert.Equal(["Fact: The zeros that the server shows in front of a number (zerofill) aren't copied."], Remarks(Column(Row("int(5) unsigned zerofill"))));
            Assert.Equal(["Fact: The server shows this number rounded to 2 digits after the point. The stored number is copied, which can have more."], Remarks(Column(Row("double(5,2)", precision: 5, scale: 2))));
            Assert.Empty(Remarks(Column(Row("decimal(5,2)", precision: 5, scale: 2))));
            Assert.Equal(["Loss: The number of the coordinate system (SRID) isn't in the text."], Remarks(Column(Row("point"), true)));
            Assert.Equal(["Loss: The number of the coordinate system (SRID) isn't in the text.",
                "Fact: In a geographic coordinate system (SRID 4326, say) the text has the latitude before the longitude, as MySQL writes it."], Remarks(Column(Row("point"))));
            Assert.Equal(["Fact: The column is invisible in the source: SELECT * doesn't show it."], Remarks(Column(Row("int", extra: "INVISIBLE"))));
        }

        [Theory]
        [InlineData("int", "auto_increment", null, true, null)]
        [InlineData("bigint unsigned", "auto_increment", null, true, null)]
        [InlineData("double", "auto_increment", null, false, "Loss: The source numbers this column, which isn't copied for double.")]
        [InlineData("bigint(20)", "", "nextval(`d`.`my ``s`)", true, "Loss: The source numbers this column with a sequence. Its steps and limits aren't copied.")]
        [InlineData("bigint(20)", "", "(nextval(`d`.`s`) * 2)", false, null)]
        [InlineData("int", "", "nextval(`d`.`s`) + nextval(`d`.`s`)", false, null)]
        [InlineData("int", "", "5", false, null)]
        [InlineData("int", "VIRTUAL GENERATED", null, false, null)]
        public void Numbered_columns(string type, string extra, string? defaultValue, bool isNumbered, string? remark)
        {
            var column = Column(Row(type, extra: extra, defaultValue: defaultValue), true);

            Assert.Equal(isNumbered, column.Shared.IsNumbered);
            Assert.Equal(remark is null ? [] : [remark], Remarks(column));
        }

        [Fact]
        public void Name_NULL_and_key_are_the_columns()
        {
            var column = Column(Row("int", key: 2)).Shared;
            Assert.Equal(("c`1", true, 2), (column.Name, column.IsNullable, column.KeyPosition));

            var leftOut = MySqlSourceColumns.LeftOut(Row("int", key: 1), "why");
            Assert.Equal(new LeftOutColumn("c`1", "int", "why", true), leftOut);
        }

        [Theory]
        [InlineData("select,insert,update,references", true)]
        [InlineData("SELECT", true)]
        [InlineData("insert", false)]
        [InlineData("", false)]
        public void Only_a_right_to_read_counts(string privileges, bool expected) => Assert.Equal(expected, MySqlSourceColumns.CanRead(Row("int", privileges: privileges)));

        // ---- The table ----

        private static string[] TableRemarks(string engine, string type = "BASE TABLE", bool canRead = true, bool hasTableRight = true, bool isKeyUnknown = false, bool hasPeriodKey = false)
            => [.. MySqlSourceColumns.TableRemarks(new MySqlSourceTableRow { Engine = engine, TableType = type }, canRead, hasTableRight, isKeyUnknown, hasPeriodKey).Select(remark => $"{remark.Weight}: {remark.Text}")];

        [Fact]
        public void What_the_table_loses_is_said()
        {
            Assert.Empty(TableRemarks("InnoDB"));
            Assert.Equal(["Fact: While the rows are read, others can't change them: the storage engine Aria locks the table."], TableRemarks("Aria"));
            Assert.Equal(["Loss: The app doesn't know whether the storage engine ndbcluster keeps others from changing rows during the copy. Rows that are changed meanwhile may be missing, doubled or half old."],
                TableRemarks("ndbcluster"));
            Assert.Equal(
                [
                    "Loss: You have rights to single columns of this table only. If it has more columns, the server doesn't show them, and they aren't copied.",
                    "Loss: The server doesn't tell you whether the table has a primary key, so none is copied.",
                    "Loss: Only the table's current rows are copied, not their history.",
                    "Loss: The primary key also keeps periods from overlapping (WITHOUT OVERLAPS), which isn't copied."
                ], TableRemarks("InnoDB", "SYSTEM VERSIONED", hasTableRight: false, isKeyUnknown: true, hasPeriodKey: true));
            Assert.Equal(["Blocks: You aren't allowed to read this table."], TableRemarks("MyISAM", canRead: false, hasTableRight: false));
        }

        // ---- The SELECT ----

        [Theory]
        [InlineData("int", null, "CAST(`c``1` AS CHAR)")]
        [InlineData("float", null, "CAST(`c``1` AS DOUBLE)")]
        [InlineData("bit(3)", null, "CAST(`c``1` + 0 AS CHAR)")]
        [InlineData("timestamp", null, "CAST(UNIX_TIMESTAMP(`c``1`) AS CHAR)")]
        [InlineData("varchar(5)", "utf8mb4", "`c``1`")]
        [InlineData("varchar(5)", "ucs2", "`c``1`")]
        [InlineData("varbinary(5)", null, "`c``1`")]
        public void How_each_type_is_asked_for(string type, string? set, string expected)
            => Assert.Equal($"SELECT {expected}, 0 FROM `t``x`", MySqlTransferSource.Select("t`x", [Column(Row(type, 5, 3, set: set))]));

        // The server can answer these with NULL for a value, so it also says whether the column is NULL.
        [Theory]
        [InlineData("varchar(5)", "latin1", "CONVERT(`c``1` USING utf8mb4), IF(`c``1` IS NULL, NULL, 0), 0")]
        [InlineData("vector(5)", null, "HEX(`c``1`), IF(`c``1` IS NULL, NULL, 0), 0")]
        [InlineData("point", null, "IF(COALESCE(LENGTH(`c``1`) DIV 4, 0) <= 33554432, ST_AsText(`c``1`), NULL), IF(COALESCE(LENGTH(`c``1`) DIV 4, 0) <= 33554432, `c``1`, NULL), COALESCE(LENGTH(`c``1`) DIV 4, 0)")]
        public void These_are_asked_for_with_a_check(string type, string? set, string expected)
            => Assert.Equal($"SELECT {expected} FROM `t`", MySqlTransferSource.Select("t", [Column(Row(type, 5, set: set))]));

        [Fact]
        public void Long_values_are_counted_first()
        {
            var text = Column(Row("longtext", set: "utf8mb4"));
            var bytes = Column(Row("blob"));
            var number = Column(Row("int"));

            const string size = "COALESCE(LENGTH(`c``1`) DIV 4, 0) + COALESCE(2 * LENGTH(`c``1`), 0)";
            Assert.Equal($"SELECT IF({size} <= 33554432, `c``1`, NULL), CAST(`c``1` AS CHAR), IF({size} <= 33554432, `c``1`, NULL), {size} FROM `t`", MySqlTransferSource.Select("t", [text, number, bytes]));
        }

        [Fact]
        public void A_character_set_that_the_server_cannot_convert_as_a_whole_is_checked()
        {
            Assert.DoesNotContain("REPLACE", Column(Row("varchar(5)", 5, set: "latin1")).Check);
            Assert.Null(Column(Row("varchar(5)", 5, set: "utf16")).Check);
            Assert.Contains("REPLACE", Column(Row("varchar(5)", 5, set: "ascii")).Check);
            // One that the app has never heard of too.
            Assert.Contains("REPLACE", Column(Row("varchar(5)", 5, set: "newset")).Check);
        }
    }
}

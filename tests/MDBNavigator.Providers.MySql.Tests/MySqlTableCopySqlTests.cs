using MDBNavigator.Providers.Abstractions;
using System.Text;

namespace MDBNavigator.Providers.MySql.Tests
{
    // What a table copy makes, reads, refuses and says, from catalog rows. That values survive it is tested against real servers
    // (API tests, MySqlTableCopyTests and MySqlTableCopyServersTests).
    public class MySqlTableCopySqlTests
    {
        private static readonly MySqlServerInfo MySql = MySqlServerInfo.Parse("8.4.13");
        private static readonly MySqlServerInfo MariaDb = MySqlServerInfo.Parse("11.8.10-MariaDB");
        private static readonly IReadOnlySet<string> Collations = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "utf8mb4_0900_ai_ci", "utf8mb4_bin", "latin1_bin", "utf16_general_ci" };

        // set "": no character set and collation, as MySQL's catalog has an enum or a set of binary.
        private static MySqlCopyColumn Column(string name, string columnType, string? set = null, bool nullable = true, bool isMariaDb = false, string extra = "", MySqlColumnDefinition? definition = null)
        {
            var type = columnType.Split('(', ' ')[0];
            var numbers = columnType.Contains('(') && !columnType.Contains('\'') ? columnType.Split('(', ')')[1].Split(',') : [];
            var isText = type.Contains("char") || type.Contains("text") || type is "enum" or "set";
            return new MySqlCopyColumn(new MySqlEditColumnRow
            {
                Name = name, DataType = type, ColumnType = columnType, IsNullable = nullable, Extra = extra, CharacterSet = isText && set != "" ? set ?? "utf8mb4" : null, Collation = !isText || set == "" ? null : set == "binary" ? set : (set ?? "utf8mb4") + "_bin",
                NumericScale = numbers.Length == 2 ? long.Parse(numbers[1]) : type == "decimal" ? 0 : null, DateTimePrecision = numbers.Length == 1 && type.Contains("time") ? long.Parse(numbers[0]) : null,
                OctetLength = type is "longtext" or "longblob" ? 4294967295 : type is "text" or "blob" ? 65535 : null, MaxLength = numbers.Length == 1 && isText ? long.Parse(numbers[0]) : null
            }, isMariaDb, definition ?? new MySqlColumnDefinition { Name = name });
        }

        private static MySqlCopyTable Table(string definition, MySqlServerInfo server, params MySqlCopyColumn[] columns)
        {
            var parsed = MySqlTableDefinition.Parse(definition);
            return new MySqlCopyTable
            {
                Name = "t", Server = server, Definition = parsed, Info = new MySqlCopyTableRow { Engine = "InnoDB", Transactions = "YES", Collation = "utf8mb4_0900_ai_ci" },
                Columns = columns
            };
        }

        private static MySqlCopyTable Table(params MySqlCopyColumn[] columns) => Table("CREATE TABLE `t` (`a` int)", MySql, columns);

        private static MySqlColumnDefinition Definition(string line) => MySqlTableDefinition.Parse($"CREATE TABLE `t` ({line})").Columns.Single();

        private static bool Fits(string source, string target, string? sourceSet = null, string? targetSet = null)
            => MySqlTableCopySql.Fits(Column("a", source, sourceSet), Column("a", target, targetSet));

        // ---- A new table ----

        [Fact]
        public void A_new_table_is_written_from_both_catalogs()
        {
            var source = Table("CREATE TABLE `t` (`id` int, PRIMARY KEY (`v`(3),`id`), KEY `i` (`id`)) AUTO_INCREMENT=7 COMMENT='x'", MySql,
                Column("id", "int unsigned", nullable: false, extra: "auto_increment"),
                Column("v", "varchar(20)", "latin1", definition: Definition("`v` varchar(20) DEFAULT 'x' COMMENT 'c'")),
                Column("ts", "timestamp", definition: Definition("`ts` timestamp NULL ON UPDATE CURRENT_TIMESTAMP")),
                Column("g", "int", extra: "VIRTUAL GENERATED", definition: Definition("`g` int GENERATED ALWAYS AS ((`id` + 1)) VIRTUAL")));

            var plan = MySqlTableCopySql.Create(source, MySql, Collations, sameDatabase: false);

            Assert.Equal("""
                CREATE TABLE `tmp` (
                  `id` int unsigned NOT NULL AUTO_INCREMENT,
                  `v` varchar(20) CHARACTER SET latin1 COLLATE latin1_bin NULL DEFAULT 'x' COMMENT 'c',
                  `ts` timestamp NULL ON UPDATE CURRENT_TIMESTAMP,
                  `g` int GENERATED ALWAYS AS ((`id` + 1)) VIRTUAL,
                  PRIMARY KEY (`v`(3),`id`),
                  KEY (`id`)
                ) ENGINE=InnoDB DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci AUTO_INCREMENT=7 COMMENT='x'
                """.ReplaceLineEndings("\n"), plan.CreateTable!("tmp"));
            Assert.Equal(["id", "v", "ts"], plan.Writes.Select(write => write.Target));
            Assert.Equal(["The new table doesn't have these of the source's: indexes `i`.", "The new table has an index on `id`, because an auto-increment column needs one."], plan.Notes);
        }

        [Theory]
        [InlineData("`a` double DEFAULT 1.5e10", "double", "1.5e10")]
        [InlineData("`a` varchar(9) DEFAULT 'uuid()'", "varchar(9)", "'uuid()'")]
        [InlineData("`a` varchar(36) DEFAULT uuid()", "varchar(36)", "(uuid())")]
        [InlineData("`a` int(11) DEFAULT (1 + 2)", "int(11)", "(1 + 2)")]
        [InlineData("`a` text DEFAULT 'x'", "text", "('x')")]
        [InlineData("`a` text DEFAULT NULL", "text", "NULL")]
        [InlineData("`a` datetime(3) DEFAULT current_timestamp(3)", "datetime(3)", "current_timestamp(3)")]
        [InlineData("`a` varchar(30) DEFAULT current_timestamp()", "varchar(30)", "(current_timestamp())")]
        public void A_default_of_MariaDb_as_MySql_takes_it(string line, string type, string expected)
        {
            var source = Table("CREATE TABLE `t` (`a` int)", MariaDb, Column("a", type, isMariaDb: true, definition: Definition(line)));
            Assert.Contains($" DEFAULT {expected}\n)", MySqlTableCopySql.Create(source, MySql, Collations, false).CreateTable!("t"));
        }

        [Fact]
        public void What_the_other_server_does_not_have_is_said_or_refused()
        {
            string Refusal(MySqlCopyColumn column, MySqlServerInfo target) => Assert.Throws<InvalidScriptException>(() => MySqlTableCopySql.Create(Table(column), target, Collations, false)).Message;

            Assert.Equal("The column `a` has the type vector, which MySQL 8.4 doesn't have.", Refusal(Column("a", "vector(3)"), MySql));
            Assert.Equal("The column `a` has the type uuid, which MySQL 8.4 doesn't have.", Refusal(Column("a", "uuid", isMariaDb: true), MySql));
            Assert.Equal("The column `a` has the type hologram, which the app can't copy yet.", Refusal(Column("a", "hologram"), MySql));
            Assert.Equal("The column `a` has the character set gb18030, which the target server doesn't have.", Refusal(Column("a", "text", "gb18030"), MariaDb));
            Assert.Equal("The column `a` has something in its definition that the app doesn't know: SPARKLING.", Refusal(Column("a", "int", definition: Definition("`a` int SPARKLING")), MySql));

            var plan = MySqlTableCopySql.Create(Table(Column("a", "varchar(5)", "utf16")), MySql, Collations, false);
            Assert.Equal(["The target server doesn't have the collation of `a` (utf16_bin): there the new table uses its character set's default, and may sort and compare differently."], plan.Notes);
            Assert.Contains("`a` varchar(5) CHARACTER SET utf16 NULL", plan.CreateTable!("t"));
            var encrypted = Table("CREATE TABLE `t` (`a` int) ENCRYPTION='Y'", MySql, Column("a", "int"));
            Assert.Equal(["The source is encrypted on its server's disk. The new table is only when its server encrypts every table."], MySqlTableCopySql.Create(encrypted, MySql, Collations, false).Notes);
        }

        // ---- An existing table ----

        // A sample from each reason; the pairs with their values are tested against the servers.
        [Theory]
        [InlineData("int", "tinyint", true)]
        [InlineData("bigint unsigned", "decimal(5,0)", true)]
        [InlineData("int", "double", false)]
        [InlineData("int", "varchar(20)", false)]
        [InlineData("decimal(10,4)", "decimal(20,2)", false)]
        [InlineData("double", "float", false)]
        [InlineData("double", "double(10,2)", false)]
        [InlineData("float", "double", true)]
        [InlineData("datetime(6)", "datetime(3)", false)]
        [InlineData("datetime", "timestamp", false)]
        [InlineData("timestamp", "datetime", false)]
        [InlineData("date", "datetime", true)]
        [InlineData("varchar(20)", "char(20)", false)]
        [InlineData("char(20)", "varchar(5)", true)]
        [InlineData("enum('a','b')", "enum('a','b','c')", true)]
        [InlineData("enum('a','b')", "enum('b','a')", false)]
        [InlineData("enum('a','b')", "set('a','b')", false)]
        [InlineData("binary(3)", "varbinary(3)", true)]
        [InlineData("varbinary(3)", "binary(3)", false)]
        [InlineData("blob", "text", false)]
        [InlineData("json", "longtext", true)]
        [InlineData("longtext", "json", false)]
        [InlineData("point", "geometry", true)]
        [InlineData("geometry", "point", false)]
        [InlineData("vector(2)", "vector(3)", false)]
        public void Only_types_that_keep_every_value_or_refuse_it_fit(string source, string target, bool expected) => Assert.Equal(expected, Fits(source, target));

        [Theory]
        [InlineData("latin1", "utf8mb4", true)]
        [InlineData("utf8mb4", "latin1", true)]
        [InlineData("sjis", "sjis", true)]
        [InlineData("sjis", "utf8mb4", false)]
        [InlineData("utf8mb4", "big5", false)]
        public void Character_sets_whose_conversion_loses_a_character_without_an_error_do_not_fit(string source, string target, bool expected)
            => Assert.Equal(expected, Fits("text", "text", source, target));

        [Fact]
        public void An_append_matches_names_without_case_and_fills_the_local_time_itself()
        {
            var source = Table(Column("ID", "int"), Column("ts", "timestamp"), Column("g", "int", extra: "STORED GENERATED"), Column("gone", "int"), Column("made", "int"));
            var target = Table(Column("id", "int", nullable: false), Column("ts", "timestamp"), Column("g", "int"), Column("made", "int", extra: "VIRTUAL GENERATED"),
                Column("d", "datetime(3)", definition: Definition("`d` datetime(3) DEFAULT CURRENT_TIMESTAMP(3)")), Column("d0", "datetime", definition: Definition("`d0` datetime DEFAULT CURRENT_TIMESTAMP")));

            var plan = MySqlTableCopySql.Append(source, target);

            Assert.Equal([("ID", "id", true), ("ts", "ts", false), ("g", "g", false)], plan.Writes.Select(write => (write.Source, write.Target, write.RefusesNull)));
            // A NULL that the server gives for a column without NULL is no value of it, whatever the target takes.
            Assert.All(plan.Writes, write => Assert.False(write.IsNotNull));
            Assert.True(MySqlTableCopySql.Append(Table(Column("id", "int", nullable: false)), target).Writes.Single().IsNotNull);
            Assert.Equal(["gone", "made"], plan.Skipped);
            Assert.True(plan.InUtc);
            Assert.Equal([("d", "LEFT(@mdbnav_now, 23)"), ("d0", "LEFT(@mdbnav_now, 19)")], plan.Fills);
            Assert.Empty(plan.Notes);
            // Without a timestamp the session's zone stays, and the server fills in its own time.
            var plain = MySqlTableCopySql.Append(Table(Column("id", "int")), target);
            Assert.False(plain.InUtc);
            Assert.Empty(plain.Fills);
        }

        [Fact]
        public void An_append_refuses_with_all_the_columns_that_do_not_fit()
        {
            var refusal = Assert.Throws<InvalidScriptException>(() => MySqlTableCopySql.Append(Table(Column("a", "double"), Column("b", "text", "sjis"), Column("c", "int")), Table(Column("a", "float"), Column("b", "text"), Column("c", "int"))));
            Assert.Equal("Some values could change on the way: `a` double into float, `b` text (sjis) into text (utf8mb4). Change the target's columns, or copy into a new table.", refusal.Message);
        }

        [Fact]
        public void The_mode_of_an_append_is_the_sessions_but_strict_and_open_for_stored_dates()
        {
            var words = MySqlTableCopySql.AppendSqlMode("ANSI_QUOTES,NO_ZERO_IN_DATE,NO_ZERO_DATE,TRADITIONAL,EMPTY_STRING_IS_NULL").Split(',');
            Assert.Contains("STRICT_ALL_TABLES", words);
            Assert.Contains("NO_AUTO_VALUE_ON_ZERO", words);
            Assert.Contains("ALLOW_INVALID_DATES", words);
            Assert.DoesNotContain("NO_ZERO_DATE", words);
            Assert.DoesNotContain("NO_ZERO_IN_DATE", words);
            Assert.DoesNotContain("TRADITIONAL", words);
            Assert.DoesNotContain("EMPTY_STRING_IS_NULL", words);
        }

        // ---- Generated columns and time zones ----

        private static MySqlCopyColumn Generated(string name, string columnType, string expression, bool stored = false)
            => Column(name, columnType, extra: stored ? "STORED GENERATED" : "VIRTUAL GENERATED",
                definition: Definition($"`{name}` {columnType} GENERATED ALWAYS AS ({expression}) {(stored ? "STORED" : "VIRTUAL")}"));

        // The rows are read in the source session's own zone, so a virtual column gives what clients see, however it depends on it.
        [Fact]
        public void An_append_takes_virtual_columns_and_reads_every_timestamp_as_a_number()
        {
            var source = Table(Column("ts", "timestamp(3)"), Column("s", "varchar(40)"), Generated("d", "datetime", "cast(`s` as datetime)"), Generated("v", "timestamp", "`s`"));
            var target = Table(Column("ts", "timestamp(3)"), Column("s", "varchar(40)"), Column("d", "datetime"), Column("v", "timestamp"));

            var plan = MySqlTableCopySql.Append(source, target);

            Assert.Equal([MySqlValueForm.Timestamp, MySqlValueForm.Bytes, MySqlValueForm.Text, MySqlValueForm.Timestamp], plan.Writes.Select(write => write.Form));
            Assert.Equal("SELECT CAST(UNIX_TIMESTAMP(`ts`) AS CHAR), CAST(`s` AS BINARY), CAST(`d` AS CHAR), CAST(UNIX_TIMESTAMP(`v`) AS CHAR), 0 FROM `t`",
                MySqlTableCopySql.Select(plan, "t", 70000));
        }

        [Theory]
        // The zero timestamp; a real one starts at 1970-01-01 00:00:01.
        [InlineData("0", "0000-00-00 00:00:00")]
        [InlineData("0.000000", "0000-00-00 00:00:00")]
        [InlineData("1", "1970-01-01 00:00:01.000000")]
        // The two moments that are 02:30 in Europe/Berlin on 2026-10-25.
        [InlineData("1792888200.123456", "2026-10-25 00:30:00.123456")]
        [InlineData("1792891800.123", "2026-10-25 01:30:00.123000")]
        // MariaDB's last one, from 11.5. A double has no room for its microseconds.
        [InlineData("4294967295.999999", "2106-02-07 06:28:15.999999")]
        public void A_timestamps_seconds_are_the_moment_in_UTC(string seconds, string expected) => Assert.Equal(expected, MySqlTableCopySql.UtcText(seconds));

        [Theory]
        [InlineData("STRICT_TRANS_TABLES,PAD_CHAR_TO_FULL_LENGTH,NO_UNSIGNED_SUBTRACTION", "STRICT_TRANS_TABLES,NO_UNSIGNED_SUBTRACTION")]
        [InlineData("PIPES_AS_CONCAT,ANSI_QUOTES,IGNORE_SPACE,ORACLE", "PIPES_AS_CONCAT,ANSI_QUOTES,IGNORE_SPACE,ORACLE")]
        [InlineData("", "")]
        public void The_rows_are_read_in_the_sessions_own_mode_without_padding(string mode, string expected) => Assert.Equal(expected, MySqlTableCopySql.RowSqlMode(mode));

        // A new table's stored columns are computed by the target in UTC. Whatever has to do with dates or times is said.
        [Theory]
        [InlineData("int", "year(`s`)", true)]
        [InlineData("int", "hour(`s`)", true)]
        [InlineData("varchar(30)", "date_format(`s`,'%Z')", true)]
        [InlineData("varchar(30)", "cast(cast(`s` as datetime) as char)", true)]
        [InlineData("varchar(30)", "(`s` + interval 1 hour)", true)]
        [InlineData("datetime", "`s`", true)]
        [InlineData("datetime", "json_unquote(json_extract(`j`,_utf8mb4'$.at'))", true)]
        [InlineData("datetime", "from_unixtime(`n`)", true)]
        [InlineData("varchar(64)", "@@time_zone", true)]
        [InlineData("varchar(20)", "dayname(`t`)", true)]
        [InlineData("bigint", "(`ts` + 0)", true)]
        [InlineData("int", "if((`ts` is null),`n`,NULL)", true)]
        // Through another generated column, virtual or stored.
        [InlineData("bigint", "(`v` + 1)", true)]
        [InlineData("bigint", "(`st` + 1)", true)]
        [InlineData("bigint", "(`n` + 1)", false)]
        [InlineData("varchar(64)", "concat(`s`,'x')", false)]
        [InlineData("varchar(64)", "json_unquote(json_extract(`j`,_utf8mb4'$.name'))", false)]
        // A column's name is no word of the expression.
        [InlineData("varchar(64)", "upper(`updated by`)", false)]
        [InlineData("varchar(64)", "concat(`updated by`,'`',hour(`s`))", true)]
        public void A_new_table_says_which_stored_columns_may_depend_on_the_time_zone(string type, string expression, bool expected)
        {
            MySqlCopyColumn[] columns =
            [
                Column("ts", "timestamp"), Column("n", "bigint"), Column("t", "time"), Column("s", "varchar(40)"), Column("j", "json"), Column("updated by", "varchar(9)"),
                Generated("v", "bigint", "unix_timestamp(`s`)"), Generated("st", "bigint", "to_days(`s`)", stored: true)
            ];
            const string note = "The new table computed the stored generated column {0} itself, in UTC. It has to do with dates or times: where the result depends on the time zone, it can differ from the source's.";

            var notes = MySqlTableCopySql.Create(Table([.. columns, Generated("g", type, expression, stored: true)]), MySql, Collations, false).Notes;

            Assert.Equal([string.Format(note, expected ? "`st`, `g`" : "`st`")], notes);
            // A virtual one is computed by whoever reads it.
            var asVirtual = MySqlTableCopySql.Create(Table([.. columns, Generated("g", type, expression)]), MySql, Collations, false).Notes;
            Assert.Equal([string.Format(note, "`st`")], asVirtual);
        }

        [Theory]
        [InlineData("concat(`v`,_utf8mb4'????')", true)]
        [InlineData("concat(`v`,_binary'\\0?')", true)]
        [InlineData("concat(`v`,'it\\'s','a''?')", true)]
        [InlineData("concat(`why?`,'`','no')", false)]
        public void A_question_mark_inside_a_text_is_found(string expression, bool expected) => Assert.Equal(expected, MySqlTableCopySql.HasQuestionMarkInText(expression));

        // The servers may show an emoji as a ?, and the new table would compute another text in every row.
        [Fact]
        public void A_generated_column_with_a_question_mark_in_a_text_is_refused_and_a_default_gets_a_note()
        {
            foreach (var server in new[] { MySql, MariaDb })
            {
                var source = Table("CREATE TABLE `t` (`a` int)", server, Column("g", "varchar(9)", extra: "VIRTUAL GENERATED", isMariaDb: server.IsMariaDb,
                    definition: Definition("`g` varchar(9) GENERATED ALWAYS AS (concat('?','x')) VIRTUAL")));

                var refusal = Assert.Throws<InvalidScriptException>(() => MySqlTableCopySql.Create(source, server, Collations, false));

                Assert.Equal("The definition of the column `g` has a ? inside a text, which the server may show instead of an emoji and similar characters: "
                    + "the new table could compute another text. Make the table yourself and copy into it.", refusal.Message);
            }
            var withDefault = Table(Column("d", "varchar(9)", definition: Definition("`d` varchar(9) DEFAULT '?'")));
            Assert.StartsWith("The definition of `d` has a ?", Assert.Single(MySqlTableCopySql.Create(withDefault, MySql, Collations, false).Notes));
        }

        [Fact]
        public void Between_the_two_servers_a_new_table_says_that_it_computes_generated_columns_itself()
        {
            foreach (var (from, to) in new[] { (MySql, MariaDb), (MariaDb, MySql), (MySql, MySql), (MariaDb, MariaDb) })
            {
                var source = Table("CREATE TABLE `t` (`a` int)", from, Column("a", "int", isMariaDb: from.IsMariaDb), Generated("g", "int", "(`a` + 1)"),
                    Generated("h", "int", "(`a` + 2)", stored: true));

                var notes = MySqlTableCopySql.Create(source, to, Collations, false).Notes;

                Assert.Equal(from.IsMariaDb == to.IsMariaDb ? [] : ["The new table computes the generated column `g`, `h` itself, and MySQL and MariaDB can compute some expressions differently."], notes);
            }
        }

        // ---- Enums and sets of binary ----

        [Theory]
        // MySQL has no character set for them in its catalog, MariaDB says binary.
        [InlineData("")]
        [InlineData("binary")]
        public void A_new_table_keeps_the_character_set_binary(string set)
        {
            var source = Table(Column("e", "enum(x'ff','b')", set), Column("s", "set('a')", set));

            var create = MySqlTableCopySql.Create(source, MySql, new HashSet<string>(Collations) { "binary" }, false).CreateTable!("t");

            Assert.Contains("`e` enum(x'ff','b') CHARACTER SET binary COLLATE binary NULL", create);
            Assert.Contains("`s` set('a') CHARACTER SET binary COLLATE binary NULL", create);
        }

        [Theory]
        [InlineData("enum(x'ff',x'fe','c')", "", "enum('a','b','c')", "", false)]
        [InlineData("enum(x'ff',x'fe','c')", "", "enum(x'fe',x'ff','c')", "", false)]
        [InlineData("enum(x'ff',x'fe','c')", "", "enum(x'ff',x'fe','c')", "", true)]
        [InlineData("enum('?','b')", "binary", "enum('?','b','c')", "binary", false)]
        [InlineData("enum('a')", "", "enum('a','b')", "", false)]
        [InlineData("enum('a')", "binary", "enum('a')", "", true)]
        [InlineData("enum('é')", "", "enum('é')", "utf8mb4", true)]
        [InlineData("enum('é')", "latin1", "enum('é')", "", false)]
        [InlineData("enum('é')", "", "enum('é')", "latin1", false)]
        [InlineData("set('a')", "", "set('a','b')", "utf8mb4", false)]
        [InlineData("enum('a')", "", "varchar(9)", "utf8mb4", false)]
        // A member that MySQL writes as bytes in another character set: its list can't be compared either.
        [InlineData("enum(x'81')", "latin1", "enum('a')", "latin1", false)]
        public void Members_that_are_bytes_go_only_into_the_same_type(string source, string sourceSet, string target, string targetSet, bool expected)
            => Assert.Equal(expected, Fits(source, target, sourceSet, targetSet));

        // ---- The catalogs ----

        // A global sql_select_limit cut the catalog's columns, and the copy left the others out without a word.
        // ---- Texts in expressions ----

        // As MySQL writes them, and as MariaDB reads them exactly; null: not for sure.
        [Theory]
        [InlineData("(concat(`a`,_utf8mb4'x y'))", "(concat(`a`,_utf8mb4'x y'))")]
        [InlineData("(concat(`a`,_binary'ab'))", "(concat(`a`,_binary'ab'))")]
        [InlineData(@"(concat(`a`,_utf8mb4' o\'clock',_utf8mb4'a\\b'))", @"(concat(`a`,' o''clock','a\\b'))")]
        [InlineData(@"(_utf8mb4'l\nl\0\Z\\\'')", @"('l\nl\0\Z\\''')")]
        [InlineData("(_utf8mb4'é€')", "('é€')")]
        [InlineData(@"((case `it's` when _utf8mb3'o\'k' then 1 else 2 end))", @"((case `it's` when 'o''k' then 1 else 2 end))")]
        [InlineData(@"(_binary'a\\b')", null)]
        [InlineData("(_latin1'é')", null)]
        [InlineData("(_utf8mb4 X'C3A9')", null)]
        [InlineData("(_latin1 0xE9)", null)]
        [InlineData("(concat(0x27,`a`))", "(concat(0x27,`a`))")]
        [InlineData("(_utf8mb4'open)", null)]
        public void A_text_that_MariaDb_would_read_wrongly_is_written_without_its_character_set(string expression, string? expected)
            => Assert.Equal(expected, MySqlTableCopySql.ExpressionForMariaDb(expression));

        [Theory]
        [InlineData(@"concat(`a`,'o\'k\\','é\n')", true)]
        [InlineData("concat(`a`,_utf8mb4'x y')", true)]
        [InlineData("concat(`a`,_utf8mb4'é')", false)]
        [InlineData(@"concat(_utf8mb4'a\x08')", false)]
        // What é and a line break look like once MariaDB has shown them.
        [InlineData("concat(_utf8mb4'xC3xA9','z')", false)]
        [InlineData("concat('lx0Al','z')", false)]
        [InlineData("concat(_utf8mb4''','z')", false)]
        public void A_text_that_MariaDb_may_show_wrongly_is_not_taken(string expression, bool expected)
            => Assert.Equal(expected, MySqlTableCopySql.IsShownRightByMariaDb(expression));

        [Fact]
        public void An_expression_is_rewritten_or_refused_by_its_columns_name()
        {
            MySqlCopyTable From(MySqlServerInfo server, string line) => Table("CREATE TABLE `t` (`a` int)", server, Column("x", "varchar(20)", definition: Definition(line), isMariaDb: server.IsMariaDb));
            string Made(MySqlCopyTable source, MySqlServerInfo target) => MySqlTableCopySql.Create(source, target, Collations, false).CreateTable!("t");
            var fromMySql = From(MySql, @"`x` varchar(20) DEFAULT (concat(_utf8mb4'o\'k',_utf8mb4'x'))");

            Assert.Contains(@"DEFAULT (concat('o''k',_utf8mb4'x'))", Made(fromMySql, MariaDb));
            Assert.Contains(@"DEFAULT (concat(_utf8mb4'o\'k',_utf8mb4'x'))", Made(fromMySql, MySql));
            Assert.StartsWith("MariaDB wouldn't read a text in the definition of the column `x` as MySQL does",
                Assert.Throws<InvalidScriptException>(() => Made(From(MySql, "`x` varchar(20) DEFAULT (_latin1'é')"), MariaDb)).Message);
            foreach (var target in new[] { MySql, MariaDb })
            {
                Assert.StartsWith("MariaDB doesn't show the definition of the column `x` as it is",
                    Assert.Throws<InvalidScriptException>(() => Made(From(MariaDb, "`x` varchar(20) DEFAULT concat(_utf8mb4'é','z')"), target)).Message);
                // A text that is the whole default is shown as it is.
                Assert.Contains("DEFAULT 'x41'", Made(From(MariaDb, "`x` varchar(20) DEFAULT 'x41'"), target));
            }
        }

        // ---- Generated columns of the target ----

        [Fact]
        public void The_plan_names_the_columns_that_the_target_computes_and_whether_a_bare_name_is_enough()
        {
            MySqlCopyColumn Generated(string name) => Column(name, "int", extra: "STORED GENERATED", definition: new MySqlColumnDefinition { Name = name, Generated = "(1)", IsStored = true });
            var source = Table(Column("a", "int"), Generated("g"));
            MySqlCopyColumn With(string name, string type, string value) => Column(name, type, definition: Definition($"`{name}` {type} DEFAULT {value}"));
            var target = Table(Column("a", "int"), Generated("g2"));

            var created = MySqlTableCopySql.Create(source, MySql, Collations, false);
            Assert.Equal(["g"], created.Computed);
            Assert.True(created.AreShortNamesSure);
            var appended = MySqlTableCopySql.Append(source, target);
            Assert.Equal(["g2"], appended.Computed);
            Assert.True(appended.AreShortNamesSure);
            // A default that is an expression is computed with each row and can be rounded; a literal was, once, with the table.
            // Not a column that the copy writes, or fills with the local time itself.
            var withDefaults = Table(With("a", "int", "(1 + 1)"), With("now", "date", "(now())"), With("maria", "date", "current_timestamp()"), With("third", "decimal(4,2)", "((1 / 3))"),
                With("plain", "int", "5"), With("text", "varchar(9)", "'f(x)'"), With("none", "int", "NULL"), Column("bare", "int"),
                With("local", "datetime", "CURRENT_TIMESTAMP"), Column("ts", "timestamp"));
            Assert.Equal(["now", "maria", "third"], MySqlTableCopySql.Append(Table(Column("a", "int"), Column("ts", "timestamp")), withDefaults).Computed);

            Assert.False(MySqlTableCopySql.Append(source, new MySqlCopyTable { Name = "t", Server = MySql, Info = target.Info, Columns = target.Columns, Triggers = ["tr"] }).AreShortNamesSure);
            Assert.False(MySqlTableCopySql.Append(source, new MySqlCopyTable { Name = "t", Server = MySql, Info = target.Info, Columns = target.Columns, HidesTriggers = true }).AreShortNamesSure);
            // A note about `x' at row 1 for column 'g` ends as one about `g`.
            Assert.False(MySqlTableCopySql.Append(source, Table(Column("a", "int"), Column("x'y", "int"), Generated("g2"))).AreShortNamesSure);
        }

        [Fact]
        public void A_column_that_the_catalog_does_not_list_is_not_left_out()
        {
            var definition = MySqlTableDefinition.Parse("CREATE TABLE `t` (`a` int, `b` int)");
            var rows = new[] { new MySqlEditColumnRow { Name = "a", DataType = "int", ColumnType = "int" } };

            var refusal = Assert.Throws<InvalidScriptException>(() => MySqlTableCopySql.Columns("t", rows, definition, false));

            Assert.Equal("The server's catalog doesn't list the column `b` of the table t, so it can't be copied.", refusal.Message);
        }

        // ---- The rows ----

        [Fact]
        public void The_select_reads_exact_forms_and_leaves_long_values_out_of_a_row_that_is_too_long()
        {
            var table = Table(Column("n", "int"), Column("f", "float"), Column("s", "set('a')"), Column("d", "datetime"), Column("v", "varchar(5)"), Column("b", "longblob"), Column("j", "json"), Column("odd `", "point"));
            Assert.Equal("SELECT CAST(`n` AS CHAR), CAST(`f` AS DOUBLE), CAST(CAST(`s` AS UNSIGNED) AS CHAR), CAST(`d` AS CHAR), CAST(`v` AS BINARY), "
                + "IF(IFNULL(OCTET_LENGTH(`b`), 0) + IFNULL(JSON_STORAGE_SIZE(`j`), 0) + IFNULL(OCTET_LENGTH(`odd ```), 0) <= 70000, CAST(`b` AS BINARY), NULL), "
                + "IF(IFNULL(OCTET_LENGTH(`b`), 0) + IFNULL(JSON_STORAGE_SIZE(`j`), 0) + IFNULL(OCTET_LENGTH(`odd ```), 0) <= 70000, CAST(CAST(`j` AS CHAR) AS BINARY), NULL), "
                + "IF(IFNULL(OCTET_LENGTH(`b`), 0) + IFNULL(JSON_STORAGE_SIZE(`j`), 0) + IFNULL(OCTET_LENGTH(`odd ```), 0) <= 70000, CAST(`odd ``` AS BINARY), NULL), "
                + "IFNULL(OCTET_LENGTH(`b`), 0) + IFNULL(JSON_STORAGE_SIZE(`j`), 0) + IFNULL(OCTET_LENGTH(`odd ```), 0) FROM `t`",
                MySqlTableCopySql.Select(MySqlTableCopySql.Append(table, table), "t", 70000));
            // A column of 64 KB counts too when a packet can be shorter than its values: MariaDB gives NULL for those.
            var text = Table(Column("a", "text"));
            Assert.Equal("SELECT CAST(`a` AS BINARY), 0 FROM `t`", MySqlTableCopySql.Select(MySqlTableCopySql.Append(text, text), "t", 65535));
            Assert.StartsWith("SELECT IF(IFNULL(OCTET_LENGTH(`a`), 0) <= 15360, ", MySqlTableCopySql.Select(MySqlTableCopySql.Append(text, text), "t", 15360));
        }

        // An enum whose members the catalog can't show travels as text, which the server refuses rather than mistakes.
        [Fact]
        public void Enums_travel_by_number_only_when_their_members_are_sure()
        {
            Assert.True(MySqlTableCopySql.Append(Table(Column("e", "enum('a')")), Table(Column("e", "enum('a')"))).Writes.Single().IsEnumNumber);
            Assert.Equal(MySqlValueForm.Bytes, MySqlTableCopySql.Append(Table(Column("e", "enum('?')")), Table(Column("e", "enum('?')"))).Writes.Single().Form);
        }

        [Theory]
        [InlineData("[1, 1.5, -9223372036854775808, 18446744073709551615, 123456789012345, 0.12345678901234]", false)]
        [InlineData("{\"1e5\": \"0.1234567890123456789 \\\" 1e9\"}", false)]
        [InlineData("[1.10]", true)]
        [InlineData("[1.0, 100.0, 10]", false)]
        [InlineData("[0.1234567890123456]", true)]
        [InlineData("[1, 1e5]", true)]
        [InlineData("[18446744073709551616]", true)]
        [InlineData("-12345678901234.56", true)]
        public void Numbers_that_MySql_may_read_as_their_neighbour(string json, bool expected) => Assert.Equal(expected, MySqlTableCopySql.HasUnsafeNumber(Encoding.UTF8.GetBytes(json)));

        [Theory]
        [InlineData("Data too long for column 'v' at row 3", "Data too long for column 'v' at row 1003")]
        [InlineData("Duplicate entry 'at row 3' for key 'PRIMARY'", "Duplicate entry 'at row 3' for key 'PRIMARY'")]
        public void The_servers_row_is_counted_from_the_tables_first_row(string message, string expected) => Assert.Equal(expected, MySqlRowWriter.InRow(message, 1000));
    }
}

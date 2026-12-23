namespace MDBNavigator.Providers.MySql.Tests
{
    // SHOW CREATE TABLE taken apart. The texts are what the two servers wrote (MySQL 8.4, MariaDB 11.8).
    public class MySqlTableDefinitionTests
    {
        private const string MySql = """
            CREATE TABLE `odd ``t` (
              `id` bigint unsigned NOT NULL AUTO_INCREMENT COMMENT 'it''s, (a) \\ ` DEFAULT 5',
              `v` varchar(20) CHARACTER SET latin2 COLLATE latin2_bin NOT NULL DEFAULT 'a''b, c)',
              `b` bit(3) DEFAULT b'101',
              `d` datetime(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3) ON UPDATE CURRENT_TIMESTAMP(3),
              `x` varchar(9) DEFAULT (concat(_utf8mb4'(',_utf8mb4'\'',uuid())),
              `g` int GENERATED ALWAYS AS ((`id` * 2)) VIRTUAL,
              `s` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci GENERATED ALWAYS AS (concat(`v`,_latin2')')) STORED NOT NULL,
              `h` int DEFAULT '5' /*!80023 INVISIBLE */,
              `p` point NOT NULL /*!80003 SRID 4326 */,
              `n` int DEFAULT NULL,
              PRIMARY KEY (`v`(3),`id` DESC),
              UNIQUE KEY `u,1` (`id`),
              KEY `i1` ((lower(`v`))),
              SPATIAL KEY `sp` (`p`),
              CONSTRAINT `f1` FOREIGN KEY (`n`) REFERENCES `parent` (`id`) ON DELETE SET NULL,
              CONSTRAINT `c1` CHECK ((`n` > 0))
            ) ENGINE=InnoDB AUTO_INCREMENT=77 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='AUTO_INCREMENT=5 it''s' /*!80016 ENCRYPTION='Y' */
            /*!50100 PARTITION BY RANGE (`id`)
            (PARTITION p0 VALUES LESS THAN (10) COMMENT = 'x' ENGINE = InnoDB) */
            """;

        private const string MariaDb = """
            CREATE TABLE `t` (
              `u` uuid NOT NULL DEFAULT uuid(),
              `q` int(11) DEFAULT nextval(`db`.`sq`),
              `j` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL CHECK (json_valid(`j`)),
              `c` int(11) DEFAULT 3 CHECK (`c` > 1),
              `z` varchar(100) /*M!100301 COMPRESSED*/ DEFAULT NULL,
              `w` int(11) DEFAULT NULL WITHOUT SYSTEM VERSIONING,
              `ts` timestamp NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
              `rs` timestamp(6) GENERATED ALWAYS AS ROW START,
              `re` timestamp(6) GENERATED ALWAYS AS ROW END,
              `d1` date NOT NULL,
              `d2` date NOT NULL,
              PRIMARY KEY (`u`,`re`),
              UNIQUE KEY `k` (`c`,`pe` WITHOUT OVERLAPS),
              PERIOD FOR SYSTEM_TIME (`rs`, `re`),
              PERIOD FOR `pe` (`d1`, `d2`)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci `ENCRYPTED`=YES WITH SYSTEM VERSIONING
            """;

        private static MySqlColumnDefinition Column(MySqlTableDefinition table, string name) => table.Columns.Single(column => column.Name == name);

        [Fact]
        public void Every_clause_of_a_column_is_found()
        {
            var table = MySqlTableDefinition.Parse(MySql);

            Assert.Equal(["id", "v", "b", "d", "x", "g", "s", "h", "p", "n"], table.Columns.Select(column => column.Name));
            Assert.All(table.Columns, column => Assert.Null(column.Unknown));
            Assert.Equal(@"'it''s, (a) \\ ` DEFAULT 5'", Column(table, "id").Comment);
            Assert.Null(Column(table, "id").Default);
            Assert.Equal("'a''b, c)'", Column(table, "v").Default);
            Assert.Equal("b'101'", Column(table, "b").Default);
            Assert.Equal(("CURRENT_TIMESTAMP(3)", "CURRENT_TIMESTAMP(3)"), (Column(table, "d").Default, Column(table, "d").OnUpdate));
            Assert.Equal(@"(concat(_utf8mb4'(',_utf8mb4'\'',uuid()))", Column(table, "x").Default);
            Assert.Equal(("((`id` * 2))", false), (Column(table, "g").Generated, Column(table, "g").IsStored));
            Assert.Equal(("(concat(`v`,_latin2')'))", true), (Column(table, "s").Generated, Column(table, "s").IsStored));
            Assert.Equal(("'5'", true), (Column(table, "h").Default, Column(table, "h").IsInvisible));
            Assert.Equal("4326", Column(table, "p").Srid);
            Assert.Equal("NULL", Column(table, "n").Default);
        }

        [Fact]
        public void What_is_not_a_column_is_found_by_its_kind()
        {
            var table = MySqlTableDefinition.Parse(MySql);

            Assert.Equal(["`v`(3)", "`id` DESC"], table.PrimaryKey.Select(part => part.Text));
            Assert.Equal(["u,1"], table.UniqueKeys);
            Assert.Equal(["i1", "sp"], table.Indexes);
            Assert.Equal(["f1"], table.ForeignKeys);
            Assert.Equal(["c1"], table.Checks);
            Assert.Equal("77", table.NextAutoIncrement);
            Assert.Equal("'AUTO_INCREMENT=5 it''s'", table.Comment);
            Assert.True(table.IsPartitioned);
            Assert.True(table.IsEncrypted);
            Assert.False(table.HasHistory);
        }

        [Fact]
        public void MariaDBs_own_clauses()
        {
            var table = MySqlTableDefinition.Parse(MariaDb);

            Assert.All(table.Columns, column => Assert.Null(column.Unknown));
            Assert.Equal("uuid()", Column(table, "u").Default);
            Assert.Equal("nextval(`db`.`sq`)", Column(table, "q").Default);
            Assert.Equal((true, false), (Column(table, "j").IsJson, Column(table, "j").HasCheck));
            Assert.Equal((false, true, "3"), (Column(table, "c").IsJson, Column(table, "c").HasCheck, Column(table, "c").Default));
            Assert.Equal("current_timestamp()", Column(table, "ts").OnUpdate);
            Assert.Equal(["rs", "re"], table.Columns.Where(column => column.IsRowPeriod).Select(column => column.Name));
            Assert.Equal(["u", "re"], table.PrimaryKey.Select(part => part.Name));
            Assert.Equal((true, true, true, false), (table.HasHistory, table.HasPeriod, table.IsEncrypted, table.IsPartitioned));
        }

        // A word of a newer server must not be dropped without anybody knowing.
        [Fact]
        public void An_unknown_word_is_kept_and_a_broken_text_is_an_error()
        {
            Assert.Equal(["int unsigned zerofill", "enum('a)','b')", "text"],
                MySqlTableDefinition.Parse("CREATE TABLE `t` (`a` int unsigned zerofill NOT NULL, `b` enum('a)','b') DEFAULT NULL, `c` text)").Columns.Select(column => column.Type));
            Assert.Equal("SPARKLING", MySqlTableDefinition.Parse("CREATE TABLE `t` (`a` int NOT NULL SPARKLING)").Columns.Single().Unknown);
            Assert.Throws<FormatException>(() => MySqlTableDefinition.Parse("CREATE TABLE `t` (`a` int DEFAULT 'x)"));
            Assert.Throws<FormatException>(() => MySqlTableDefinition.Parse("CREATE VIEW `v`"));
        }
    }
}

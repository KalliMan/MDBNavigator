using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.MySql.Tests
{
    // The SQL text of an import, and what it refuses before it reads a row. That the script does what an import does is tested against
    // real servers (API tests, MySqlCsvImportTests).
    public class MySqlTableImportSqlTests
    {
        private static TableImportSpec Spec(params ImportColumn[] columns) => new() { Schema = "db", Table = "t", Mode = TableImportMode.Create, Columns = columns };

        private static MySqlCopyColumn Column(string name, string type, string extra = "", MySqlColumnDefinition? definition = null) => new(new MySqlEditColumnRow
        {
            Name = name, DataType = type.Split('(')[0], ColumnType = type, IsNullable = true, Extra = extra, DateTimePrecision = 0, CharacterSet = type.Contains("text") ? "utf8mb4" : null, Collation = type.Contains("text") ? "utf8mb4_bin" : null
        }, false, definition ?? new MySqlColumnDefinition { Name = name });

        private static MySqlCopyTable Table(string transactions, params MySqlCopyColumn[] columns) => new()
        {
            Name = "t", Server = MySqlServerInfo.Parse("8.4.13"), Definition = MySqlTableDefinition.Parse("CREATE TABLE `t` (`a` int)"),
            Info = new MySqlCopyTableRow { Engine = transactions == "YES" ? "InnoDB" : "MyISAM", Transactions = transactions, Collation = "utf8mb4_bin" }, Columns = columns
        };

        [Fact]
        public void A_new_table_has_the_chosen_types_and_takes_NULL_everywhere()
        {
            var types = Enum.GetValues<ImportColumnType>();
            var columns = MySqlTableImportSql.NewColumns(Spec([.. types.Select(type => new ImportColumn($"{type}`", type))]), false);
            Assert.Equal("CREATE TABLE `x``y` (\n    " + string.Join(",\n    ", types.Select((type, i) => $"`{type}``` {columns[i].NewType} NULL")) + "\n) ENGINE=InnoDB", MySqlTableImportSql.CreateTable("x`y", columns, true));
            Assert.EndsWith("\n) ENGINE=InnoDB DEFAULT CHARACTER SET utf8mb4", MySqlTableImportSql.CreateTable("t", columns, false));
            Assert.Equal(["longtext", "int", "bigint", "decimal(38,10)", "boolean", "date", "datetime(6)", "datetime(6)", "char(36)", "json"],
                new[] { ImportColumnType.Text, ImportColumnType.Integer, ImportColumnType.BigInt, ImportColumnType.Numeric, ImportColumnType.Boolean, ImportColumnType.Date, ImportColumnType.Timestamp,
                    ImportColumnType.TimestampTz, ImportColumnType.Uuid, ImportColumnType.Jsonb }.Select(type => new MySqlImportColumn("c", type, true).NewType));
        }

        [Fact]
        public void Names_that_the_server_would_change_or_refuse_late_are_refused()
        {
            string Refusal(params ImportColumn[] columns) => Assert.Throws<InvalidScriptException>(() => MySqlTableImportSql.NewColumns(Spec(columns), false)).Message;
            Assert.Equal($"The name \"{new string('x', 65)}\" is longer than 64 characters, the limit of MySQL and MariaDB.", Refusal(new ImportColumn(new string('x', 65), ImportColumnType.Text)));
            Assert.Equal("The name \"a🐞\" has a character that MySQL and MariaDB don't allow in names, such as an emoji.", Refusal(new ImportColumn("a🐞", ImportColumnType.Text)));
            Assert.Equal("A table can have at most 1,017 columns in MySQL and MariaDB, and 1,018 were chosen.", Refusal([.. Enumerable.Range(0, 1018).Select(i => new ImportColumn($"c{i}", ImportColumnType.Integer))]));
        }

        [Fact]
        public void An_existing_table_must_be_able_to_undo_and_its_columns_to_take_the_values()
        {
            string Refusal(MySqlCopyTable table, string name) => Assert.Throws<InvalidScriptException>(() => MySqlTableImportSql.ExistingColumns(Spec(new ImportColumn(name, null)), table)).Message;
            Assert.Equal("The table t uses the storage engine MyISAM, which can't undo an import that fails half-way. Import into a new table instead.", Refusal(Table("NO", Column("a", "int")), "a"));
            var table = Table("YES", Column("a", "int"), Column("g", "int", "VIRTUAL GENERATED"), Column("p", "point"));
            Assert.Equal("Table t has no column named b.", Refusal(table, "b"));
            Assert.Equal("Column g is generated, so its values can't be imported.", Refusal(table, "g"));
            Assert.Equal("Column p has the type point, whose values can't be imported from a file.", Refusal(table, "p"));
            Assert.Equal("a", MySqlTableImportSql.ExistingColumns(Spec(new ImportColumn("A", null)), table).Single().Edit.Name);
        }

        [Fact]
        public void The_script_of_a_new_table()
        {
            var columns = MySqlTableImportSql.NewColumns(Spec(new("id", ImportColumnType.Integer), new("t", ImportColumnType.Text), new("d", ImportColumnType.Numeric)), false);
            var rows = new[] { new string?[] { "1", "it's \\", "1.5" }, ["2", null, null] }.Select(row => row.Select((value, i) => columns[i].Read(value).Text).ToArray()).ToList();
            var script = MySqlTableImportSql.Script("t", columns, rows, true, "STRICT_TRANS_TABLES", true, null);
            Assert.StartsWith("-- Import into `t`: the first 2 rows of the file. Import sends every row.\n-- MySQL can't undo a CREATE TABLE, so after an error this script leaves the table, without rows.\n", script);
            Assert.Contains("\n-- Import makes a decimal column wider than here if a later row needs it.\n", script);
            Assert.EndsWith("CREATE TABLE `t` (\n    `id` int NULL,\n    `t` longtext NULL,\n    `d` decimal(38,10) NULL\n) ENGINE=InnoDB;\n\nSTART TRANSACTION;\n\nINSERT INTO `t` (`id`, `t`, `d`) VALUES\n    (1, "
                + MySqlSqlLiteral.For("it's \\") + ", 1.5000000000),\n    (2, NULL, NULL);\n\nCOMMIT;", script);
        }

        [Fact]
        public void The_script_of_an_existing_table_with_timestamps_runs_in_UTC_and_sets_the_zone_back()
        {
            var table = Table("YES", Column("ts", "timestamp"), Column("made", "datetime", definition: new MySqlColumnDefinition { Name = "made", Default = "CURRENT_TIMESTAMP" }));
            var columns = MySqlTableImportSql.ExistingColumns(Spec(new ImportColumn("ts", null)), table);
            var script = MySqlTableImportSql.Script("t", columns, [["2026-10-25 00:30:00"]], false, "", true, MySqlTableCopySql.Filled(table, new HashSet<string> { "ts" }));
            Assert.DoesNotContain("CREATE TABLE", script);
            Assert.True(script.IndexOf("SET @mdbnav_now = CAST(NOW(6) AS CHAR);", StringComparison.Ordinal) < script.IndexOf("SET SESSION time_zone = '+00:00';", StringComparison.Ordinal));
            Assert.Contains("INSERT INTO `t` (`ts`, `made`) VALUES\n    ('2026-10-25 00:30:00', LEFT(@mdbnav_now, 19));", script);
            Assert.EndsWith("COMMIT;\nSET SESSION time_zone = @mdbnav_time_zone;\nSET @mdbnav_time_zone = NULL;", script);
        }

        // MariaDB makes a date a datetime in the mode ORACLE. An existing table has its types already.
        [Fact]
        public void A_new_table_is_not_made_in_the_mode_ORACLE()
        {
            Assert.Equal("PIPES_AS_CONCAT,STRICT_ALL_TABLES,NO_AUTO_VALUE_ON_ZERO", MySqlTableImportSql.NewTableSqlMode("PIPES_AS_CONCAT,ORACLE"));
            const string set = "\nSET SESSION sql_mode = REPLACE(@@SESSION.sql_mode, 'ORACLE', SPACE(0));\n";
            var columns = MySqlTableImportSql.NewColumns(Spec(new ImportColumn("d", ImportColumnType.Date)), true);
            Assert.Contains(set, MySqlTableImportSql.Script("t", columns, [["2026-01-22"]], false, "ORACLE,STRICT_ALL_TABLES", true, null));
            Assert.DoesNotContain(set, MySqlTableImportSql.Script("t", columns, [["2026-01-22"]], false, "STRICT_ALL_TABLES", true, null));
            Assert.DoesNotContain(set, MySqlTableImportSql.Script("t", columns, [["2026-01-22"]], false, "ORACLE,STRICT_ALL_TABLES", true, MySqlTableCopySql.Filled(Table("YES", Column("d", "date")), new HashSet<string> { "d" })));
        }

        [Fact]
        public void The_script_has_a_hundred_rows_in_an_INSERT()
        {
            var columns = MySqlTableImportSql.NewColumns(Spec(new ImportColumn("id", ImportColumnType.Integer)), false);
            var script = MySqlTableImportSql.Script("t", columns, [.. Enumerable.Range(0, 201).Select(i => new string?[] { $"{i}" })], false, "", true, null);
            Assert.Equal(3, script.Split("INSERT INTO").Length - 1);
        }
    }
}

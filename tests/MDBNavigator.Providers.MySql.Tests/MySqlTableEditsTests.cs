using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.MySql.Tests
{
    // The statements Apply runs and the review script shows.
    public class MySqlTableEditsTests
    {
        private static readonly MySqlEditTableRow InnoDb = new() { SqlMode = "STRICT_TRANS_TABLES", MaxAllowedPacket = 64 << 20, Engine = "InnoDB", Transactions = "YES" };

        private static MySqlEditColumnRow Row(string name, string dataType, string? columnType = null, string extra = "", string? characterSet = null, long? scale = null, long? precision = null)
            => new() { Name = name, DataType = dataType, ColumnType = columnType ?? dataType, Extra = extra, CharacterSet = characterSet, NumericScale = scale, DateTimePrecision = precision, IsNullable = true };

        // id int key, name varchar latin1, price decimal(10,2), seen timestamp(3), g generated.
        private static MySqlEditTable Table(MySqlEditTableRow? info = null, string[]? key = null) => new("items", info ?? InnoDb,
            [Row("id", "int", extra: "auto_increment"), Row("name", "varchar", "varchar(20)", characterSet: "latin1"), Row("price", "decimal", "decimal(10,2)", scale: 2),
             Row("seen", "timestamp", "timestamp(3)", precision: 3), Row("g", "int", extra: "VIRTUAL GENERATED")],
            (key ?? ["id"]).Select((name, i) => new MySqlEditKeyRow { Name = name, Position = i + 1 }).ToList(), isMariaDb: false);

        private static CellChange Cell(string column, string? value, string? original = null) => new() { Column = column, Value = value, Original = original };
        private static TableChange Insert(params CellChange[] cells) => new() { Kind = TableChangeKind.Insert, Cells = cells };
        private static TableChange Update(string key, params CellChange[] cells) => new() { Kind = TableChangeKind.Update, Key = [key], Cells = cells };
        private static TableChange Delete(string key) => new() { Kind = TableChangeKind.Delete, Key = [key], Cells = [] };

        private static string Refusal(MySqlEditTable table, params TableChange[] changes)
            => Assert.Throws<InvalidScriptException>(() => MySqlTableEdits.Validate(table, changes)).Message;

        [Fact]
        public void Deletes_come_first_then_updates_then_inserts()
        {
            var statements = MySqlTableEdits.Statements(Table(), [Insert(Cell("id", "1")), Update("2", Cell("price", "1", "2.00")), Delete("1")], literals: false);

            Assert.Equal([2, 1, 0], statements.Select(s => s.ChangeIndex));
            Assert.Equal("DELETE FROM `items`\nWHERE `id` = 1;", statements[0].Sql);
            Assert.Equal("UPDATE `items` SET `price` = 1.00\nWHERE `id` = 1\n  AND `price` = 2.00;".Replace("`id` = 1", "`id` = 2"), statements[1].Sql);
            Assert.Equal("INSERT INTO `items` (`id`)\nVALUES (1);", statements[2].Sql);
        }

        [Fact]
        public void Free_texts_are_parameters_in_Apply_and_literals_in_the_script()
        {
            var change = Update("1", Cell("name", "a\\b", "it's"));

            var apply = MySqlTableEdits.Statements(Table(), [change], literals: false).Single();
            Assert.Equal("UPDATE `items` SET `name` = @p0\nWHERE `id` = 1\n  AND CAST(`name` AS BINARY) = CAST(CONVERT(@p1 USING latin1) AS BINARY);", apply.Sql);
            Assert.Equal(["a\\b", "it's"], apply.Parameters.Select(p => (string)p.Value!));

            var script = MySqlTableEdits.Statements(Table(), [change], literals: true).Single();
            Assert.Equal("UPDATE `items` SET `name` = CONCAT('a', CHAR(92 USING utf8mb4), 'b')\nWHERE `id` = 1\n  AND CAST(`name` AS BINARY) = CAST(CONVERT('it''s' USING latin1) AS BINARY);", script.Sql);
            Assert.Empty(script.Parameters);
        }

        [Fact]
        public void A_NULL_original_is_IS_NULL_and_a_NULL_value_is_NULL()
            => Assert.Equal("UPDATE `items` SET `name` = NULL\nWHERE `id` = 1\n  AND `name` IS NULL;",
                MySqlTableEdits.Statements(Table(), [Update("1", Cell("name", null, null))], literals: false).Single().Sql);

        [Fact]
        public void An_insert_without_values_takes_the_defaults()
            => Assert.Equal("INSERT INTO `items` () VALUES ();", MySqlTableEdits.Statements(Table(), [Insert()], literals: false).Single().Sql);

        [Fact]
        public void Values_are_written_in_the_form_they_are_shown()
            => Assert.Equal("INSERT INTO `items` (`id`, `price`)\nVALUES (7, 1.50);",
                MySqlTableEdits.Statements(Table(), [Insert(Cell("id", "007"), Cell("price", "1.5"))], literals: false).Single().Sql);

        [Fact]
        public void A_table_that_cannot_roll_back_is_refused()
        {
            var table = Table(new MySqlEditTableRow { SqlMode = "", MaxAllowedPacket = 1 << 24, Engine = "MyISAM", Transactions = "NO" });
            Assert.Contains("MyISAM", table.ReadOnlyReason);
            Assert.False(table.IsEditable);
            Assert.Equal(table.ReadOnlyReason, Refusal(table, Insert()));
        }

        [Fact]
        public void A_key_column_the_user_cannot_see_makes_the_table_read_only()
            => Assert.Contains("\"hidden\" is hidden from this user", Table(key: ["id", "hidden"]).ReadOnlyReason);

        [Theory]
        [InlineData("g", "1", "the column \"g\" can't be changed (the database computes it)")]
        [InlineData("nope", "1", "the column \"nope\" does not exist")]
        [InlineData("price", "1.234", "the value for \"price\" can't be saved as it was typed: decimal keeps 2 decimal places, and the value has more")]
        [InlineData("seen", "2026-01-01 00:00:00.0001", "the value for \"seen\" can't be saved as it was typed: timestamp(3) keeps 3 digits of a second, and the value has more")]
        public void A_value_that_cannot_be_saved_as_typed_is_refused_before_anything_runs(string column, string value, string message)
            => Assert.Equal("Change 1: " + message + ".", Refusal(Table(), Insert(Cell(column, value))));

        [Fact]
        public void Requests_that_do_not_fit_the_table_are_refused()
        {
            Assert.Equal("Change 1: an update or delete needs the row's key.", Refusal(Table(), new TableChange { Kind = TableChangeKind.Delete, Cells = [] }));
            Assert.Equal("Change 1: a key is only for updates and deletes.", Refusal(Table(), new TableChange { Kind = TableChangeKind.Insert, Key = ["1"], Cells = [] }));
            Assert.Equal("Change 1: the key has 2 values, the table's key has 1.", Refusal(Table(), new TableChange { Kind = TableChangeKind.Delete, Key = ["1", "2"], Cells = [] }));
            Assert.Equal("Change 1: an update must change at least one column.", Refusal(Table(), Update("1")));
            Assert.Equal("Change 1: the column \"id\" appears twice.", Refusal(Table(), Insert(Cell("id", "1"), Cell("id", "2"))));
            Assert.Equal("Change 1: the loaded value of \"price\" isn't one this column can have.", Refusal(Table(), Update("1", Cell("price", "1", "x"))));
            Assert.Equal("Change 1: the loaded value of \"id\" isn't one this column can have.", Refusal(Table(), Delete("1.5")));
        }

        // Once the other row is gone, the first update would give its row the key the second one looks for.
        [Fact]
        public void An_update_that_takes_the_key_of_another_updated_row_is_refused()
        {
            Assert.Equal("Change 1: it gives the row the key of the row in change 2. Apply one of the two first, then the other.",
                Refusal(Table(), Update("1", Cell("id", "02")), Update("2", Cell("name", "x", null))));
            MySqlTableEdits.Validate(Table(), [Update("1", Cell("id", "2")), Delete("2")]);
        }

        // MariaDB reads more than one spelling of a uuid or an address as the same value (all measured); loaded is how it shows it.
        [Theory]
        [InlineData("uuid", "123e4567-e89b-12d3-a456-426614174000", "123E4567-E89B-12D3-A456-426614174000")]
        [InlineData("uuid", "123e4567-e89b-12d3-a456-426614174000", "123e4567e89b12d3a456426614174000")]
        [InlineData("uuid", "123e4567-e89b-12d3-a456-426614174000", "123e-4567e89b12d3a456426614174000")]
        [InlineData("inet4", "10.0.0.1", "010.000.0.01")]
        [InlineData("inet6", "::1", "0:0:0:0:0:0:0:1")]
        [InlineData("inet6", "fe80::1", "FE80:0000::0001")]
        [InlineData("inet6", "::ffff:1.2.3.4", "1.2.3.4")]
        [InlineData("inet6", "::ffff:10.0.0.1", "::FFFF:010.0.0.1")]
        public void A_uuid_or_an_address_written_otherwise_is_the_same_key(string type, string loaded, string typed)
        {
            var table = new MySqlEditTable("t", InnoDb, [Row("k", type)], [new MySqlEditKeyRow { Name = "k", Position = 1 }], isMariaDb: true);

            Assert.Contains("the key of the row in change 2", Refusal(table, Update("other", Cell("k", typed, "other")), Update(loaded, Cell("k", "new", "c"))));
        }

        [Theory]
        [InlineData("uuid", "123e4567-e89b-12d3-a456-426614174000", "123e4567-e89b-12d3-a456-426614174001")]
        [InlineData("inet4", "8.0.0.1", "010.0.0.1")]
        [InlineData("inet6", "::1.2.3.4", "1.2.3.4")]
        [InlineData("inet6", "::1", "not an address")]
        public void Another_uuid_or_address_is_another_key(string type, string loaded, string typed)
        {
            var table = new MySqlEditTable("t", InnoDb, [Row("k", type)], [new MySqlEditKeyRow { Name = "k", Position = 1 }], isMariaDb: true);

            MySqlTableEdits.Validate(table, [Update("other", Cell("k", typed, "other")), Update(loaded, Cell("k", "new", "c"))]);
        }

        // MariaDB would save "now" in a timestamp, and any server the next number in an auto-increment column.
        [Fact]
        public void NULL_for_a_column_that_does_not_allow_it_is_refused()
        {
            var table = new MySqlEditTable("t", InnoDb,
                [new MySqlEditColumnRow { Name = "id", DataType = "int", ColumnType = "int", Extra = "auto_increment" },
                 new MySqlEditColumnRow { Name = "seen", DataType = "timestamp", ColumnType = "timestamp" }, Row("v", "int")],
                [new MySqlEditKeyRow { Name = "id", Position = 1 }], isMariaDb: true);

            Assert.Equal("Change 1: the column \"id\" doesn't allow NULL.", Refusal(table, Insert(Cell("id", null))));
            Assert.Equal("Change 1: the column \"seen\" doesn't allow NULL.", Refusal(table, Insert(Cell("seen", null))));
            Assert.Equal("Change 1: the column \"seen\" doesn't allow NULL.", Refusal(table, Update("1", Cell("seen", null, "2026-01-01 00:00:00"))));
            // Left out, the server fills them.
            MySqlTableEdits.Validate(table, [Insert(), Insert(Cell("v", null)), Update("1", Cell("v", null, "1"))]);
        }

        // Only these run in UTC (MySqlTableEditor).
        [Fact]
        public void A_statement_that_writes_or_compares_a_timestamp_runs_in_UTC()
        {
            const string Time = "2026-01-01 00:00:00";
            var statements = MySqlTableEdits.Statements(Table(),
                [Insert(Cell("seen", Time)), Insert(Cell("seen", null)), Insert(Cell("id", "1")), Update("1", Cell("seen", null, Time)),
                 Update("2", Cell("seen", Time, null)), Update("3", Cell("seen", null, null)), Update("4", Cell("price", "1", "2")), Delete("5")], literals: false);

            Assert.Equal([0, 3, 4], statements.Where(statement => statement.InUtc).Select(statement => statement.ChangeIndex).Order());

            // A timestamp in the key is compared by every update and delete.
            var keyed = Table(key: ["seen"]);
            Assert.All(MySqlTableEdits.Statements(keyed, [Delete(Time), Update(Time, Cell("price", "1", "2"))], literals: false), statement => Assert.True(statement.InUtc));
        }

        // MySQL carries it out only when something else in the row changes too.
        [Fact]
        public void Json_that_MySQL_would_not_save_is_refused()
        {
            var table = new MySqlEditTable("t", InnoDb, [Row("id", "int"), Row("j", "json"), Row("n", "int")], [new MySqlEditKeyRow { Name = "id", Position = 1 }], isMariaDb: false);
            const string Message = "Change 1: MySQL would not save the new value for \"j\": to its JSON it is equal to the one that is there (1 and 1.0 are the same number). Apply another value first, then this one.";
            Assert.Equal(Message, Refusal(table, Update("1", Cell("j", "1.0", "1"))));
            Assert.Equal(Message, Refusal(table, Update("1", Cell("j", "1.0", "1"), Cell("n", "05", "5"))));
            MySqlTableEdits.Validate(table, [Update("1", Cell("j", "1.0", "1"), Cell("n", "6", "5"))]);
            MySqlTableEdits.Validate(table, [Update("1", Cell("j", "1.0", null)), Insert(Cell("j", "1.0"))]);
        }

        [Fact]
        public void A_statement_larger_than_the_server_takes_is_refused()
        {
            var small = Table(new MySqlEditTableRow { SqlMode = "", MaxAllowedPacket = 4096, Engine = "InnoDB", Transactions = "YES" });
            Assert.StartsWith("Change 1: the statement would be larger than this server takes in one piece (max_allowed_packet, 4,096 bytes)",
                Refusal(small, Insert(Cell("name", new string('é', 800)))));
            MySqlTableEdits.Validate(small, [Insert(Cell("name", new string('é', 700)))]);
        }

        [Theory]
        [InlineData("STRICT_TRANS_TABLES,NO_ENGINE_SUBSTITUTION", "STRICT_TRANS_TABLES,NO_ENGINE_SUBSTITUTION,STRICT_ALL_TABLES,NO_AUTO_VALUE_ON_ZERO")]
        [InlineData("NO_BACKSLASH_ESCAPES,STRICT_ALL_TABLES", "STRICT_ALL_TABLES,NO_AUTO_VALUE_ON_ZERO")]
        [InlineData("", "STRICT_ALL_TABLES,NO_AUTO_VALUE_ON_ZERO")]
        [InlineData("EMPTY_STRING_IS_NULL,STRICT_ALL_TABLES", "STRICT_ALL_TABLES,NO_AUTO_VALUE_ON_ZERO")]
        [InlineData("PIPES_AS_CONCAT,ANSI_QUOTES,NO_AUTO_VALUE_ON_ZERO", "PIPES_AS_CONCAT,ANSI_QUOTES,NO_AUTO_VALUE_ON_ZERO,STRICT_ALL_TABLES")]
        public void Apply_runs_strict_without_backslash_trouble(string session, string mode) => Assert.Equal(mode, MySqlTableEdits.ApplySqlMode(session));

        [Fact]
        public void The_script_is_one_transaction_with_Applys_settings()
        {
            var table = Table(new MySqlEditTableRow { SqlMode = "NO_ENGINE_SUBSTITUTION", MaxAllowedPacket = 1 << 24, Engine = "InnoDB", Transactions = "YES" });
            var script = MySqlTableEdits.Script(table,
                [Insert(Cell("id", "0")), Update("1", Cell("seen", "2026-01-01 00:00:00", null)), Delete("2"), Update("3", Cell("price", "1", "2.00"))]);

            Assert.Equal("""
                -- 4 change(s) to `items`. Apply runs them in one transaction.
                -- Apply also undoes everything when an UPDATE or a DELETE finds no row, because the row was changed or deleted since it was loaded.
                -- A MySQL script can't check a statement's row count, so this one doesn't: it commits all the same.
                -- The tab shows timestamp values in UTC, so a statement with one runs in UTC, the others in the session's own time zone.
                -- In a statement in UTC, NOW() and CURRENT_TIMESTAMP (a datetime default, ON UPDATE, a trigger) give UTC too,
                -- and so does a timestamp that a trigger or a stored generated column turns into a datetime.
                SET @mdbnav_time_zone = COALESCE(@mdbnav_time_zone, @@SESSION.time_zone);
                -- As in Apply: a value that doesn't fit a column is refused, not changed; a 0 in an auto-increment column stays 0.
                SET SESSION sql_mode = CONCAT(@@SESSION.sql_mode, ',STRICT_ALL_TABLES,NO_AUTO_VALUE_ON_ZERO');
                START TRANSACTION;

                DELETE FROM `items`
                WHERE `id` = 2;

                SET SESSION time_zone = '+00:00';
                UPDATE `items` SET `seen` = '2026-01-01 00:00:00'
                WHERE `id` = 1
                  AND `seen` IS NULL;
                SET SESSION time_zone = @mdbnav_time_zone;
                UPDATE `items` SET `price` = 1.00
                WHERE `id` = 3
                  AND `price` = 2.00;

                INSERT INTO `items` (`id`)
                VALUES (0);
                SET @mdbnav_time_zone = NULL;

                COMMIT;
                """.ReplaceLineEndings("\n"), script);
        }

        // Two statements in UTC in a row need one switch, and the zone is put back once; between others it is switched each time.
        // Where the script ends in UTC, the zone is put back before the COMMIT.
        [Fact]
        public void The_script_switches_the_zone_only_where_the_next_statement_needs_the_other_one()
        {
            const string Time = "2026-01-01 00:00:00";
            static string[] Zones(string script) => script.Split('\n')
                .Select(line => line.StartsWith("SET SESSION time_zone = ") ? (line.Contains('@') ? "session" : "utc")
                    : line.StartsWith("UPDATE") ? "update" : line.StartsWith("INSERT") ? "insert" : line == "COMMIT;" ? "commit" : null)
                .OfType<string>().ToArray();

            Assert.Equal(["utc", "insert", "insert", "session", "commit"],
                Zones(MySqlTableEdits.Script(Table(), [Insert(Cell("seen", Time)), Insert(Cell("seen", Time))])));
            Assert.Equal(["utc", "update", "session", "update", "utc", "insert", "session", "insert", "commit"],
                Zones(MySqlTableEdits.Script(Table(), [Update("1", Cell("seen", Time, null)), Update("2", Cell("price", "1", "2")), Insert(Cell("seen", Time)), Insert(Cell("id", "9"))])));
            Assert.Equal(["insert", "commit"], Zones(MySqlTableEdits.Script(Table(), [Insert(Cell("id", "9"))])));
        }

        [Fact]
        public void The_script_turns_off_the_mode_that_makes_an_empty_text_NULL()
            => Assert.Contains("SET SESSION sql_mode = REPLACE(@@SESSION.sql_mode, 'EMPTY_STRING_IS_NULL', SPACE(0));\nSTART TRANSACTION;",
                MySqlTableEdits.Script(Table(new MySqlEditTableRow { SqlMode = "STRICT_TRANS_TABLES,EMPTY_STRING_IS_NULL", MaxAllowedPacket = 1 << 24, Engine = "InnoDB", Transactions = "YES" }),
                    [Insert(Cell("name", ""))]));

        [Fact]
        public void A_script_in_a_strict_session_without_timestamps_has_no_settings()
            => Assert.Equal("""
                -- 1 change(s) to `items`. Apply runs them in one transaction.
                -- Apply also undoes everything when an UPDATE or a DELETE finds no row, because the row was changed or deleted since it was loaded.
                -- A MySQL script can't check a statement's row count, so this one doesn't: it commits all the same.
                START TRANSACTION;

                INSERT INTO `items` (`name`)
                VALUES ('*/ x');

                COMMIT;
                """.ReplaceLineEndings("\n"), MySqlTableEdits.Script(Table(), [Insert(Cell("name", "*/ x"))]));
    }
}

using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using static MDBNavigator.Providers.SqlServer.Tests.SqlServerEditColumns;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The statements the Edit Data tab's changes become. That they do the right thing on a server is in the API tests
    // (SqlServerTableDataTests).
    public class SqlServerTableEditsTests
    {
        private static SqlServerEditTable Table(params SqlServerEditColumnRow[] columns) => new("dbo", "t]1", columns);

        private static readonly SqlServerEditTable Standard = Table(
            Row("id", "int", key: 1),
            Row("name", "nvarchar", maxLength: 20),
            Row("code", "varchar", maxLength: 10, collation: "Cyrillic_General_CI_AS"),
            Row("made", "datetimeoffset", scale: 0),
            Row("total", "int", computed: true));

        private static CellChange Cell(string column, string? value, string? original = null) => new() { Column = column, Value = value, Original = original };
        private static TableChange Update(string[] key, params CellChange[] cells) => new() { Kind = TableChangeKind.Update, Key = key, Cells = cells };
        private static TableChange Insert(params CellChange[] cells) => new() { Kind = TableChangeKind.Insert, Cells = cells };
        private static TableChange Delete(params string[] key) => new() { Kind = TableChangeKind.Delete, Key = key, Cells = [] };

        private static string Refused(SqlServerEditTable table, params TableChange[] changes)
            => Assert.Throws<InvalidScriptException>(() => SqlServerTableEdits.Validate(table, changes)).Message;

        private static string Sql(SqlServerEditTable table, TableChange change)
        {
            SqlServerTableEdits.Validate(table, [change]);
            return Assert.Single(SqlServerTableEdits.Statements(table, [change], literals: true)).Sql;
        }

        [Fact]
        public void An_update_names_the_row_by_its_key_and_checks_the_loaded_values_exactly()
        {
            Assert.Equal(
                "UPDATE [dbo].[t]]1] SET [name] = N'b', [code] = NULL, [made] = CONVERT(datetimeoffset(0), N'2026-01-22 10:00:00 +02:00', 121)\n"
                + "WHERE [id] = N'1'\n"
                + "  AND [name] = N'a ' COLLATE Latin1_General_BIN2 AND DATALENGTH([name]) = 4\n"
                + "  AND CONVERT(nvarchar(max), [code]) = N'ж' COLLATE Latin1_General_BIN2 AND DATALENGTH(CONVERT(nvarchar(max), [code])) = 2\n"
                + "  AND [made] IS NULL;",
                Sql(Standard, Update(["1"], Cell("name", "b", "a "), Cell("code", null, "ж"), Cell("made", "2026-01-22 10:00 +02:00"))));
        }

        [Theory]
        [InlineData("nvarchar", "Ab ", "[k] = N'Ab ' AND [k] = N'Ab ' COLLATE Latin1_General_BIN2 AND DATALENGTH([k]) = 6")]
        [InlineData("varchar", "ж", "[k] = CONVERT(varchar(8000), N'ж' COLLATE Cyrillic_General_CI_AS) AND CONVERT(nvarchar(max), [k]) = N'ж' COLLATE Latin1_General_BIN2 AND DATALENGTH(CONVERT(nvarchar(max), [k])) = 2")]
        [InlineData("varbinary", "0x0100", "[k] = CONVERT(varbinary(8000), N'0x0100', 1) AND DATALENGTH([k]) = 2")]
        [InlineData("datetimeoffset", "2026-01-22 10:00:00 +02:00", "[k] = CONVERT(datetimeoffset(0), N'2026-01-22 10:00:00 +02:00', 121) AND CONVERT(varbinary(16), [k]) = CONVERT(varbinary(16), CONVERT(datetimeoffset(0), N'2026-01-22 10:00:00 +02:00', 121))")]
        [InlineData("datetime", "2026-01-22 10:00:00.003", "[k] = CONVERT(datetime, N'2026-01-22 10:00:00.003', 121)")]
        public void A_key_value_is_compared_exactly(string type, string value, string condition)
        {
            var table = Table(Row("k", type, maxLength: 10, key: 1, collation: "Cyrillic_General_CI_AS"));

            Assert.Equal($"DELETE FROM [dbo].[t]]1]\nWHERE {condition};", Sql(table, Delete(value)));
        }

        // Both come from the same code: with the literals put in for the parameters they are the same text.
        [Fact]
        public void Apply_runs_the_statements_the_script_shows()
        {
            TableChange[] changes =
            [
                Insert(Cell("id", "5"), Cell("name", "it's\r\n"), Cell("code", "")),
                Update(["1"], Cell("name", "b", "a"), Cell("made", null, "2026-01-22 10:00:00 +02:00")),
                Delete("3"),
            ];
            SqlServerTableEdits.Validate(Standard, changes);

            var shown = SqlServerTableEdits.Statements(Standard, changes, literals: true);
            var run = SqlServerTableEdits.Statements(Standard, changes, literals: false);

            Assert.Equal([TableChangeKind.Delete, TableChangeKind.Update, TableChangeKind.Insert], run.Select(s => s.Kind));
            Assert.Equal([2, 1, 0], run.Select(s => s.ChangeIndex));
            var script = SqlServerTableEdits.Script(Standard, changes);
            for (var i = 0; i < run.Count; i++)
            {
                Assert.Empty(shown[i].Parameters);
                var filled = run[i].Parameters.Reverse().Aggregate(run[i].Sql, (sql, p) => sql.Replace(p.ParameterName, SqlServerSqlLiteral.For((string)p.Value)));
                Assert.Equal(shown[i].Sql, filled);
                Assert.Contains(shown[i].Sql + "\nIF @@ROWCOUNT <> 1 THROW 50000, ", script);
            }
        }

        [Fact]
        public void The_script_says_where_more_happens_than_it_shows()
        {
            const string after = "-- If a trigger of the table ends the transaction (COMMIT, ROLLBACK), this script can save a part of the changes, or none, without an error. Apply guards against that.\n";
            const string insteadOf = "-- The table has a trigger that runs instead of a statement and decides what is saved.\n";

            Assert.DoesNotContain("trigger", SqlServerTableEdits.Script(Standard, [Delete("1")]));
            var script = SqlServerTableEdits.Script(Table(Row("id", "int", key: 1, triggers: 1)), [Delete("1")]);
            Assert.Contains(after, script);
            Assert.DoesNotContain(insteadOf, script);
            Assert.Contains(insteadOf + after, SqlServerTableEdits.Script(Table(Row("id", "int", key: 1, triggers: 2, insteadOfTriggers: 1)), [Delete("1")]));
        }

        [Fact]
        public void A_memory_optimized_table_is_read_and_changed_with_SNAPSHOT()
        {
            var table = Table(Row("id", "int", key: 1, memory: true), Row("v", "int", memory: true));

            Assert.StartsWith("UPDATE [dbo].[t]]1] WITH (SNAPSHOT) SET ", Sql(table, Update(["1"], Cell("v", "2", "1"))));
            Assert.StartsWith("DELETE FROM [dbo].[t]]1] WITH (SNAPSHOT)\n", Sql(table, Delete("1")));
            Assert.Equal("INSERT INTO [dbo].[t]]1] WITH (SNAPSHOT) DEFAULT VALUES;", Sql(table, Insert()));
        }

        // The update would take the key another change looks for: if that row is gone meanwhile, the wrong row would change.
        [Fact]
        public void An_update_to_the_key_of_another_changed_row_is_refused()
        {
            Assert.StartsWith("Change 1: it gives the row the key of the row in change 2.",
                Refused(Standard, Update(["1"], Cell("id", "02", "1")), Update(["2"], Cell("name", "b", "a"))));
            // Its own key again, or the key of a deleted row (deletes run first), is fine.
            SqlServerTableEdits.Validate(Standard, [Update(["1"], Cell("id", "1", "1")), Update(["2"], Cell("id", "3", "2")), Delete("3")]);
        }

        [Fact]
        public void A_table_whose_key_cannot_name_a_row_is_read_only()
        {
            Assert.Contains("no primary key", Refused(Table(Row("id", "int")), Delete("1")));
            foreach (var (key, reason) in new[]
            {
                (Row("k", "int", key: 1, masked: true), "is masked for this login"),
                (Row("k", "int", key: 1, encrypted: true), "is encrypted"),
                (Row("k", "sql_variant", key: 1), "has the type sql_variant"),
                (Row("k", "vector", key: 1), "can't be compared here"),
            })
            {
                var table = Table(key, Row("v", "int"));
                Assert.False(table.IsEditable);
                Assert.Contains(reason, table.ReadOnlyReason);
                Assert.Equal(table.ReadOnlyReason, Refused(table, Delete("0")));
            }
        }

        // U+FFFD stands for any character that can't be shown, so two keys can look the same.
        [Fact]
        public void A_key_that_can_stand_for_another_one_is_refused()
        {
            var table = Table(Row("k", "nvarchar", maxLength: 10, key: 1), Row("v", "nvarchar", maxLength: 10));

            foreach (var key in new[] { "a\uFFFD", "a\uD83D", "\uDE00a" })
            {
                Assert.True(table.HasUnclearKey([key, "b"]));
                Assert.Equal("Change 1: the key value of \"k\" has a character that stands for an unknown one, so the row can't be told from others.", Refused(table, Delete(key)));
            }
            Assert.False(table.HasUnclearKey(["a😀", "\uFFFD"]));
            SqlServerTableEdits.Validate(table, [Delete("a😀")]);
        }

        [Fact]
        public void Only_keys_with_a_code_page_are_compared_with_their_text()
        {
            Assert.Equal("0", SqlServerTableEdits.IsKeyUnclear(Table(Row("k", "nvarchar", maxLength: 10, key: 1), Row("v", "varchar", maxLength: 10))));
            Assert.Contains("CONVERT(nvarchar(4000), [k]) COLLATE Japanese_BIN", SqlServerTableEdits.IsKeyUnclear(Table(Row("k", "varchar", maxLength: 10, key: 1, collation: "Japanese_BIN"))));
        }

        [Fact]
        public void A_read_only_column_or_a_bad_value_is_refused_without_repeating_the_value()
        {
            var table = Table(Row("id", "int", key: 1, identity: true), Row("secret", "nvarchar", maxLength: 10, masked: true), Row("v", "int"));

            Assert.Contains("identity column", Refused(table, Update(["1"], Cell("id", "2", "1"))));
            Assert.Contains("hidden from this login", Refused(table, Update(["1"], Cell("secret", "x", "xxxx"))));
            Assert.Contains("the database computes it", Refused(Standard, Update(["1"], Cell("total", "x", "1"))));

            var message = Refused(table, Update(["1"], Cell("v", "my-private-value", "1")));
            Assert.StartsWith("Change 1: the value for \"v\" can't be saved as it was typed: int takes", message);
            Assert.DoesNotContain("private", message);
            Assert.DoesNotContain("private", Refused(table, Update(["private"], Cell("v", "1", "1"))));
        }
    }
}

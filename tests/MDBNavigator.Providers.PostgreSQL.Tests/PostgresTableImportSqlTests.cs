using MDBNavigator.Providers.Abstractions.TableImport;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    public class PostgresTableImportSqlTests
    {
        private static TableImportSpec Spec(TableImportMode mode = TableImportMode.Create, params ImportColumn[] columns) => new()
        {
            Schema = "s",
            Table = "t",
            Mode = mode,
            Columns = columns.Length > 0 ? columns : [new ImportColumn("a", ImportColumnType.Integer), new ImportColumn("b", ImportColumnType.Text)],
        };

        private static string?[][] Rows(int count)
            => Enumerable.Range(1, count).Select(i => new string?[] { i.ToString(), "n" + i }).ToArray();

        private static string CopyLine(params string?[] values)
        {
            var text = new StringBuilder();
            PostgresTableImportSql.AppendCopyLine(text, values);
            return text.ToString();
        }

        // ---- Types ----

        [Theory]
        [InlineData(ImportColumnType.Text, "text")]
        [InlineData(ImportColumnType.Integer, "integer")]
        [InlineData(ImportColumnType.BigInt, "bigint")]
        [InlineData(ImportColumnType.Numeric, "numeric")]
        [InlineData(ImportColumnType.Boolean, "boolean")]
        [InlineData(ImportColumnType.Date, "date")]
        [InlineData(ImportColumnType.Timestamp, "timestamp")]
        [InlineData(ImportColumnType.TimestampTz, "timestamptz")]
        [InlineData(ImportColumnType.Uuid, "uuid")]
        [InlineData(ImportColumnType.Jsonb, "jsonb")]
        public void Every_type_has_its_PostgreSQL_name(ImportColumnType type, string expected)
            => Assert.Equal(expected, PostgresTableImportSql.TypeName(type));

        [Fact]
        public void An_unknown_type_is_refused()
            => Assert.Throws<ArgumentOutOfRangeException>(() => PostgresTableImportSql.TypeName((ImportColumnType)99));

        // ---- Statements ----

        [Fact]
        public void CreateTable_quotes_names_and_lists_the_columns_nullable()
            => Assert.Equal("create table \"s\".\"t\" (\n    \"a\" integer,\n    \"b\" text\n);",
                PostgresTableImportSql.CreateTable("s", "t", [new("a", ImportColumnType.Integer), new("b", ImportColumnType.Text)]));

        [Fact]
        public void CreateTable_doubles_a_quote_in_a_name()
            => Assert.Equal("create table \"my \"\"s\"\"\".\"t\"\"x\" (\n    \"a\"\"b\" date\n);",
                PostgresTableImportSql.CreateTable("my \"s\"", "t\"x", [new("a\"b", ImportColumnType.Date)]));

        [Fact]
        public void CreateTable_needs_a_type_on_every_column()
            => Assert.Throws<InvalidOperationException>(() => PostgresTableImportSql.CreateTable("s", "t", [new("a", null)]));

        [Fact]
        public void CopyIn_lists_the_columns_in_order()
            => Assert.Equal("copy \"s\".\"t\" (\"b\", \"a\") from stdin",
                PostgresTableImportSql.CopyIn("s", "t", [new("b", null), new("a", null)]));

        // ---- COPY text ----

        [Fact]
        public void A_row_is_tab_separated_and_ends_with_a_line_feed()
            => Assert.Equal("1\tAnn\n", CopyLine("1", "Ann"));

        [Fact]
        public void NULL_is_backslash_N_and_an_empty_string_is_empty()
            => Assert.Equal("\\N\t\t\\N\n", CopyLine(null, "", null));

        [Fact]
        public void Backslash_tab_and_line_breaks_become_backslash_sequences()
            => Assert.Equal("a\\\\b\\tc\\nd\\re\n", CopyLine("a\\b\tc\nd\re"));

        [Fact]
        public void The_text_of_a_literal_backslash_N_is_not_taken_for_NULL()
            => Assert.Equal("\\\\N\n", CopyLine("\\N"));

        [Fact]
        public void Other_characters_are_left_as_they_are()
            => Assert.Equal("\"q\" 'x' é €\n", CopyLine("\"q\" 'x' é €"));

        // ---- MoveSequence ----

        [Fact]
        public void MoveSequence_is_runnable_on_its_own_with_literals()
            => Assert.Equal(string.Join("\n",
                "select pg_catalog.setval(s.seq, m.maxval)",
                "from (select pg_catalog.pg_get_serial_sequence('\"s\".\"t\"', 'id')::regclass as seq) s",
                "join pg_catalog.pg_sequence ps on ps.seqrelid = s.seq",
                "cross join (select max(\"id\") as maxval from \"s\".\"t\") m",
                "where m.maxval is not null and ps.seqincrement > 0;"),
                PostgresTableImportSql.MoveSequence("s", "t", "id"));

        [Fact]
        public void MoveSequence_quotes_a_quote_in_the_names()
        {
            var sql = PostgresTableImportSql.MoveSequence("s'1", "t\"x", "i'd");
            Assert.Contains("pg_get_serial_sequence('\"s''1\".\"t\"\"x\"', 'i''d')", sql);
            Assert.Contains("max(\"i'd\")", sql);
            Assert.Contains("from \"s'1\".\"t\"\"x\") m", sql);
        }

        // ---- Script ----

        [Fact]
        public void Script_of_zero_rows_in_create_mode_has_no_insert()
            => Assert.Equal(string.Join("\n",
                "-- Import into \"s\".\"t\": 0 rows.",
                "begin;",
                "",
                "create table \"s\".\"t\" (",
                "    \"a\" integer,",
                "    \"b\" text",
                ");",
                "",
                "commit;"),
                PostgresTableImportSql.Script(Spec(), false, [], [], false));

        [Fact]
        public void Script_of_one_row_in_create_mode()
            => Assert.Equal(string.Join("\n",
                "-- Import into \"s\".\"t\": 1 rows.",
                "begin;",
                "",
                "create table \"s\".\"t\" (",
                "    \"a\" integer,",
                "    \"b\" text",
                ");",
                "",
                "insert into \"s\".\"t\" (\"a\", \"b\") values",
                "    ('1', 'it''s');",
                "",
                "commit;"),
                PostgresTableImportSql.Script(Spec(), false, [], [["1", "it's"]], false));

        [Fact]
        public void Script_writes_NULL_and_E_strings_for_backslashes()
        {
            var script = PostgresTableImportSql.Script(Spec(), false, [], [["2", null], ["a\\b", "x"]], false);
            Assert.Contains("    ('2', NULL),\n    (E'a\\\\b', 'x');", script);
        }

        [Theory]
        [InlineData(100, 1)]
        [InlineData(101, 2)]
        [InlineData(250, 3)]
        public void Script_splits_the_rows_into_inserts_of_100(int rows, int statements)
        {
            var script = PostgresTableImportSql.Script(Spec(), false, [], Rows(rows), false);
            Assert.Equal(statements, script.Split("insert into").Length - 1);
        }

        [Fact]
        public void Script_of_250_rows_has_statements_of_100_100_and_50()
        {
            var script = PostgresTableImportSql.Script(Spec(), false, [], Rows(250), false);
            var parts = script.Split("insert into").Skip(1).ToList();
            Assert.Equal([100, 100, 50], parts.Select(p => p.Split("\n    (").Length - 1));
            Assert.Contains("    ('100', 'n100');\n\ninsert into", script);
            Assert.Contains("    ('200', 'n200');\n\ninsert into", script);
            Assert.Contains("    ('250', 'n250');\n\ncommit;", script);
        }

        [Fact]
        public void Script_counts_with_thousands_separators_and_says_when_there_are_more_rows()
        {
            var script = PostgresTableImportSql.Script(Spec(), false, [], Rows(1000), true);
            Assert.StartsWith("-- Import into \"s\".\"t\": the first 1,000 rows of the file. Import sends every row, with COPY.\nbegin;", script);
        }

        [Fact]
        public void Script_without_more_rows_says_how_many_rows()
        {
            var script = PostgresTableImportSql.Script(Spec(), false, [], Rows(1000), false);
            Assert.StartsWith("-- Import into \"s\".\"t\": 1,000 rows.\nbegin;", script);
        }

        [Fact]
        public void Script_in_append_mode_has_no_create_table_and_overrides_system_values_when_asked()
        {
            var spec = Spec(TableImportMode.Append, new ImportColumn("id", null), new ImportColumn("name", null));
            var script = PostgresTableImportSql.Script(spec, true, [], [["1", "Ann"]], false);
            Assert.Equal(string.Join("\n",
                "-- Import into \"s\".\"t\": 1 rows.",
                "begin;",
                "",
                "insert into \"s\".\"t\" (\"id\", \"name\") overriding system value values",
                "    ('1', 'Ann');",
                "",
                "commit;"), script);
        }

        [Fact]
        public void Script_in_append_mode_moves_each_identity_sequence_after_the_rows()
        {
            var spec = Spec(TableImportMode.Append, new ImportColumn("id", null), new ImportColumn("n", null));
            var script = PostgresTableImportSql.Script(spec, false, ["id", "n"], [["1", "2"]], false);
            Assert.Equal(string.Join("\n\n",
                "-- Import into \"s\".\"t\": 1 rows.\nbegin;",
                "insert into \"s\".\"t\" (\"id\", \"n\") values\n    ('1', '2');",
                PostgresTableImportSql.MoveSequence("s", "t", "id"),
                PostgresTableImportSql.MoveSequence("s", "t", "n"),
                "commit;"), script);
        }

        [Fact]
        public void Script_in_append_mode_leaves_out_the_sequence_moves_when_there_are_no_rows()
        {
            var spec = Spec(TableImportMode.Append, new ImportColumn("id", null));
            var script = PostgresTableImportSql.Script(spec, false, ["id"], [], false);
            Assert.DoesNotContain("setval", script);
        }

        [Fact]
        public void Script_never_moves_sequences_in_create_mode()
        {
            var script = PostgresTableImportSql.Script(Spec(), false, ["a"], Rows(2), false);
            Assert.DoesNotContain("setval", script);
        }
    }
}

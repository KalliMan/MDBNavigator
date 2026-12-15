using MDBNavigator.Providers.Abstractions.TableImport;
using static MDBNavigator.Providers.SqlServer.Tests.SqlServerEditColumns;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    public class SqlServerImportTargetTests
    {
        private static SqlServerImportTarget New(params (string Name, ImportColumnType Type)[] columns)
            => new("my]schema", "t", [.. columns.Select(column => new SqlServerImportColumn(column.Name, column.Type))], null);

        private static SqlServerImportTarget Existing(params SqlServerEditColumnRow[] rows)
        {
            var table = new SqlServerEditTable("dbo", "t", rows);
            return new("dbo", "t", [.. table.Columns.Select(column => new SqlServerImportColumn(column))], table);
        }

        private static string Lines(params string[] lines) => string.Join("\n", lines);

        [Fact]
        public void The_script_of_a_new_table()
            => Assert.Equal(Lines(
                "-- Import into [my]]schema].[t]: 2 rows.",
                "SET XACT_ABORT ON;",
                "BEGIN TRY",
                "BEGIN TRANSACTION;",
                "",
                "CREATE TABLE [my]]schema].[t] (",
                "    [id] int NULL,",
                "    [it's] nvarchar(max) NULL,",
                "    [day] date NULL",
                ");",
                "",
                "INSERT INTO [my]]schema].[t] ([id], [it's], [day]) VALUES",
                "    (N'1', N'O''Neil', CONVERT(date, N'2024-01-02', 121)),",
                "    (N'2', NULL, NULL);",
                "IF @@ROWCOUNT <> 2 THROW 50000, N'The table did not take every row: one of its indexes leaves out duplicates (IGNORE_DUP_KEY).', 1;",
                "",
                "COMMIT TRANSACTION;",
                "END TRY",
                "BEGIN CATCH",
                "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;",
                "THROW;",
                "END CATCH;"),
                New(("id", ImportColumnType.Integer), ("it's", ImportColumnType.Text), ("day", ImportColumnType.Date)).Script([["1", "O'Neil", "2024-01-02"], ["2", null, null]], moreRows: false));

        [Fact]
        public void The_script_of_an_existing_table_says_what_it_cannot_do()
        {
            var script = Existing(Row("id", "int", identity: true, triggers: 1)).Script([.. Enumerable.Range(1, 1000).Select(i => new string?[] { $"{i}" })], moreRows: true);

            Assert.StartsWith("-- Import into [dbo].[t]: the first 1,000 rows of the file. Import sends every row.\n-- If a trigger ends the transaction", script);
            Assert.DoesNotContain("CREATE TABLE", script);
            Assert.Contains("\nSET IDENTITY_INSERT [dbo].[t] ON;\nINSERT", script);
            Assert.Contains("1;\nSET IDENTITY_INSERT [dbo].[t] OFF;\n\nCOMMIT", script);
            Assert.Equal(10, script.Split("IF @@ROWCOUNT <> 100 ").Length - 1);
        }

        [Fact]
        public void The_script_says_when_a_decimal_column_may_still_grow()
        {
            const string note = "-- Import gives a decimal column more decimal places than here if a later row needs them.";
            Assert.Contains(note, New(("n", ImportColumnType.Numeric)).Script([["1"]], moreRows: true));
            Assert.DoesNotContain(note, New(("n", ImportColumnType.Numeric)).Script([["1"]], moreRows: false));
            Assert.DoesNotContain(note, Existing(Row("n", "decimal", precision: 5)).Script([["1"]], moreRows: true));
        }

        [Fact]
        public void Without_rows_the_script_only_makes_the_table()
        {
            var script = New(("id", ImportColumnType.Integer)).Script([], moreRows: false);
            Assert.Contains(": 0 rows.", script);
            Assert.Contains("CREATE TABLE", script);
            Assert.DoesNotContain("INSERT", script);
        }

        [Fact]
        public void A_wide_file_is_split_and_put_together_by_row()
        {
            var target = New([.. Enumerable.Range(0, 501).Select(i => ($"n{i}", ImportColumnType.Integer))]);
            Assert.Equal(3, target.StagingTables);
            Assert.Equal((500, 1), target.StagedColumns(2));
            Assert.EndsWith("CREATE TABLE #mdbnavigator_import_2 (row int NOT NULL PRIMARY KEY, c500 nvarchar(60) NULL);", target.CreateStaging());
            Assert.EndsWith("""
                , c500
                FROM #mdbnavigator_import_0
                JOIN #mdbnavigator_import_1 ON #mdbnavigator_import_1.row = #mdbnavigator_import_0.row
                JOIN #mdbnavigator_import_2 ON #mdbnavigator_import_2.row = #mdbnavigator_import_0.row
                ORDER BY #mdbnavigator_import_0.row;
                """.ReplaceLineEndings("\n"), target.InsertStaged());
        }

        [Fact]
        public void Only_what_the_values_were_read_for_must_stay_as_it_was()
        {
            SqlServerEditTable Table(params SqlServerEditColumnRow[] rows) => new("dbo", "t", rows);
            var target = Existing(Row("a", "decimal", precision: 5, scale: 2), Row("b", "varchar", 10, collation: "Latin1_General_CI_AS"));

            Assert.True(target.IsStill(Table(Row("a", "decimal", precision: 5, scale: 2), Row("b", "varchar", 10, collation: "Latin1_General_CI_AS"))));
            Assert.False(target.IsStill(Table(Row("a", "decimal", precision: 5, scale: 1), Row("b", "varchar", 10, collation: "Latin1_General_CI_AS"))));
            Assert.False(target.IsStill(Table(Row("a", "decimal", precision: 5, scale: 2), Row("b", "varchar", 10, collation: "Greek_CI_AS"))));
            Assert.False(target.IsStill(Table(Row("a", "decimal", precision: 5, scale: 2, insteadOfTriggers: 1), Row("b", "varchar", 10, collation: "Latin1_General_CI_AS"))));
        }
    }
}

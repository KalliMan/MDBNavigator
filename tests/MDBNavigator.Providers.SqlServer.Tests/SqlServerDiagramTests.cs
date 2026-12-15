namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The limits and the grouping of the catalog's rows. The queries themselves are tested in the API tests (SqlServerDiagramTests).
    public class SqlServerDiagramTests
    {
        private static SqlServerDiagramColumnRow Column(string table, string? name, string schema = "dbo")
            => new() { Schema = schema, Table = table, ColumnName = name, TypeName = name is null ? null : "int" };

        private static SqlServerDiagramKeyRow Key(int id, string from, string fromColumn, string to, string toColumn)
            => new() { Id = id, Name = $"FK_{id}", FromSchema = "dbo", FromTable = from, FromColumn = fromColumn, ToSchema = "dbo", ToTable = to, ToColumn = toColumn };

        private static List<SqlServerDiagramColumnRow> Tables(int count, int columns)
            => Enumerable.Range(1, count).SelectMany(t => Enumerable.Range(1, columns).Select(c => Column($"t{t:0000}", $"c{c}"))).ToList();

        [Fact]
        public void A_database_at_the_limits_is_whole()
        {
            var diagram = SqlServerDiagram.Build(Tables(200, 100), []);

            Assert.Equal(SqlServerDiagram.MaxTables, diagram.Tables.Count);
            Assert.All(diagram.Tables, table => Assert.Equal(100, table.Columns.Count));
            Assert.False(diagram.Truncated);
        }

        // The query puts the temporal history tables last, whatever their names; Build cuts in the rows' order and never sorts.
        [Fact]
        public void The_limits_cut_in_the_order_of_the_rows_not_by_name()
        {
            var rows = Tables(200, 1).Select(row => new SqlServerDiagramColumnRow
                {
                    Schema = row.Schema, Table = "t" + row.Table, ColumnName = row.ColumnName, TypeName = row.TypeName
                })
                .Append(Column("MSSQL_TemporalHistoryFor_1", "c1")).ToList();

            var diagram = SqlServerDiagram.Build(rows, []);

            Assert.Equal(200, diagram.Tables.Count);
            Assert.DoesNotContain(diagram.Tables, table => table.Name.StartsWith("MSSQL_"));
            Assert.Equal("tt0200", diagram.Tables[^1].Name);
            Assert.True(diagram.Truncated);
        }

        [Fact]
        public void The_first_200_tables_stay_with_the_keys_between_them()
        {
            var diagram = SqlServerDiagram.Build(Tables(201, 1), [Key(1, "t0200", "c1", "t0001", "c1"), Key(2, "t0001", "c1", "t0201", "c1"), Key(3, "t0201", "c1", "t0001", "c1")]);

            Assert.Equal(200, diagram.Tables.Count);
            Assert.Equal("t0200", diagram.Tables[^1].Name);
            Assert.Equal("FK_1", Assert.Single(diagram.ForeignKeys).Name);
            Assert.True(diagram.Truncated);
        }

        // 1,000 columns a table: the row after the limit is the 21st table's first one, or the 20th's last one. Both are the
        // last table's, which is dropped.
        [Theory]
        [InlineData(0, 20)]
        [InlineData(1, 19)]
        public void A_table_the_column_limit_cuts_is_left_out_whole(int columnsOfAnEarlierTable, int whole)
        {
            var rows = Enumerable.Range(1, columnsOfAnEarlierTable).Select(c => Column("a", $"c{c}")).Concat(Tables(21, 1_000))
                .Take(SqlServerDiagram.MaxColumnRows + 1).ToList();

            var diagram = SqlServerDiagram.Build(rows, []);

            Assert.Equal(whole, diagram.Tables.Count(table => table.Columns.Count == 1_000));
            Assert.Equal(columnsOfAnEarlierTable + whole, diagram.Tables.Count);
            Assert.True(diagram.Truncated);
        }

        [Fact]
        public void A_key_over_several_columns_is_one_key_in_its_own_order()
        {
            var diagram = SqlServerDiagram.Build(
                [Column("child", "x"), Column("child", "y"), Column("parent", "a"), Column("parent", "b")],
                [Key(1, "child", "y", "parent", "a"), Key(1, "child", "x", "parent", "b"), Key(2, "child", "x", "parent", "a")]);

            Assert.Equal(["y,x>a,b", "x>a"], diagram.ForeignKeys.Select(key => $"{string.Join(',', key.FromColumns)}>{string.Join(',', key.ToColumns)}"));
        }

        [Fact]
        public void A_table_without_columns_is_there()
        {
            var table = Assert.Single(SqlServerDiagram.Build([Column("likes", null)], []).Tables);

            Assert.Equal("likes", table.Name);
            Assert.Empty(table.Columns);
        }

        [Fact]
        public void Names_that_differ_only_in_case_are_two_tables()
        {
            var diagram = SqlServerDiagram.Build([Column("Film", "id"), Column("film", "id")], [Key(1, "Film", "id", "FILM", "id")]);

            Assert.Equal(["Film", "film"], diagram.Tables.Select(table => table.Name));
            Assert.Empty(diagram.ForeignKeys);
        }
    }
}

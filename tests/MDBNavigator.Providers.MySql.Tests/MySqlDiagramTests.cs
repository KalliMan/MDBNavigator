namespace MDBNavigator.Providers.MySql.Tests
{
    // The limits and the name rules of the diagram's rows. The queries themselves are tested in the API tests (MySqlDiagramTests).
    public class MySqlDiagramTests
    {
        private const string Database = "smoke";

        private static MySqlDiagramColumnRow Column(string table, string name, bool nullable = false)
            => new() { TableName = table, Name = name, DataType = "int", IsNullable = nullable };

        private static MySqlDiagramKeyRow PrimaryKey(string table, string column)
            => new() { TableName = table, Name = "PRIMARY", ColumnName = column };

        private static MySqlDiagramKeyRow Key(string name, string from, string fromColumn, string to, string toColumn, string toSchema = Database)
            => new() { TableName = from, Name = name, ColumnName = fromColumn, ToSchema = toSchema, ToTable = to, ToColumn = toColumn };

        private static List<MySqlDiagramColumnRow> Tables(int count, int columns)
            => Enumerable.Range(1, count).SelectMany(t => Enumerable.Range(1, columns).Select(c => Column($"t{t:0000}", $"c{c}"))).ToList();

        // The reader's three reads: the tables in order (by default those of the rows, in their order), their column rows, the keys.
        private static Abstractions.Schema.DatabaseDiagram Build(IReadOnlyList<MySqlDiagramColumnRow> rows, IEnumerable<MySqlDiagramKeyRow> keys,
            long lowerCaseNames = 0, string database = Database, IReadOnlyList<string>? tables = null)
            => MySqlDiagram.Build(database, lowerCaseNames, tables ?? rows.Select(row => row.TableName).Distinct().ToList(), rows, keys);

        private static List<string> Names(int count) => Enumerable.Range(1, count).Select(t => $"t{t:0000}").ToList();

        private static string[] Keys(Abstractions.Schema.DatabaseDiagram diagram)
            => diagram.ForeignKeys.Select(key => $"{key.Name}: {key.FromSchema}.{key.FromTable}({string.Join(',', key.FromColumns)}) > {key.ToSchema}.{key.ToTable}({string.Join(',', key.ToColumns)})").ToArray();

        [Fact]
        public void A_database_at_the_limits_is_whole()
        {
            var diagram = Build(Tables(200, 100), []);

            Assert.Equal(MySqlDiagram.MaxTables, diagram.Tables.Count);
            Assert.All(diagram.Tables, table => Assert.Equal(100, table.Columns.Count));
            Assert.All(diagram.Tables, table => Assert.Equal(Database, table.Schema));
            Assert.False(diagram.Truncated);
        }

        [Fact]
        public void The_first_200_tables_stay_with_the_keys_between_them()
        {
            var diagram = Build(Tables(201, 1),
                [Key("fk_1", "t0200", "c1", "t0001", "c1"), Key("fk_2", "t0001", "c1", "t0201", "c1"), Key("fk_3", "t0201", "c1", "t0001", "c1")]);

            Assert.Equal(200, diagram.Tables.Count);
            Assert.Equal("t0200", diagram.Tables[^1].Name);
            Assert.Equal(["fk_1: smoke.t0200(c1) > smoke.t0001(c1)"], Keys(diagram));
            Assert.True(diagram.Truncated);
        }

        // 1,000 columns a table: the row after the limit is the 21st table's first one, or the 20th's last one. Both are the last
        // row's table, which is dropped, and so is every table after it (the 21st got no rows at all in the second case).
        [Theory]
        [InlineData(0, 20)]
        [InlineData(1, 19)]
        public void A_table_the_column_limit_cuts_is_left_out_whole(int columnsOfAnEarlierTable, int whole)
        {
            var rows = Enumerable.Range(1, columnsOfAnEarlierTable).Select(c => Column("a", $"c{c}")).Concat(Tables(21, 1_000))
                .Take(MySqlDiagram.MaxColumnRows + 1).ToList();
            var tables = (columnsOfAnEarlierTable > 0 ? ["a"] : new List<string>()).Concat(Names(21)).ToList();

            var diagram = Build(rows, [], tables: tables);

            Assert.Equal(whole, diagram.Tables.Count(table => table.Columns.Count == 1_000));
            Assert.Equal(columnsOfAnEarlierTable + whole, diagram.Tables.Count);
            Assert.True(diagram.Truncated);
        }

        // A table the user may see without any of its columns (MySQL and MariaDB: TRIGGER on the table alone) has no column rows.
        // It is a table of the diagram, so with it there are 201 and the last one is left out.
        [Fact]
        public void A_table_without_columns_the_user_may_see_is_drawn_empty_and_counts()
        {
            var tables = Names(200);
            tables.Insert(0, "t0000");

            var diagram = Build(Tables(200, 1), [PrimaryKey("t0000", "id"), PrimaryKey("t0001", "c1")], tables: tables);

            Assert.Equal(200, diagram.Tables.Count);
            Assert.Equal("t0000", diagram.Tables[0].Name);
            Assert.Empty(diagram.Tables[0].Columns);
            Assert.True(diagram.Tables[1].Columns[0].IsPrimaryKey);
            Assert.Equal("t0199", diagram.Tables[^1].Name);
            Assert.True(diagram.Truncated);
        }

        [Fact]
        public void The_primary_key_is_marked_by_its_rows_only()
        {
            // A foreign key's column is no primary key. MariaDB's hidden row_end of a table with history is in its primary key but
            // no column here.
            var diagram = Build(
                [Column("pair", "a"), Column("pair", "b"), Column("plain", "a"), Column("versioned", "id")],
                [PrimaryKey("pair", "b"), PrimaryKey("pair", "a"), Key("fk_plain", "plain", "a", "pair", "b"), PrimaryKey("versioned", "id"), PrimaryKey("versioned", "row_end")]);

            Assert.Equal([true, true], diagram.Tables[0].Columns.Select(column => column.IsPrimaryKey));
            Assert.Equal([false], diagram.Tables[1].Columns.Select(column => column.IsPrimaryKey));
            Assert.Equal(["id"], diagram.Tables[2].Columns.Select(column => column.Name));
            Assert.True(diagram.Tables[2].Columns[0].IsPrimaryKey);
        }

        [Fact]
        public void A_key_over_several_columns_is_one_key_in_its_own_order()
        {
            var diagram = Build(
                [Column("child", "x"), Column("child", "y"), Column("parent", "a"), Column("parent", "b")],
                [Key("fk_pair", "child", "y", "parent", "a"), Key("fk_pair", "child", "x", "parent", "b"), Key("fk_one", "child", "x", "parent", "a")]);

            Assert.Equal(["fk_pair: smoke.child(y,x) > smoke.parent(a,b)", "fk_one: smoke.child(x) > smoke.parent(a)"], Keys(diagram));
        }

        [Fact]
        public void A_table_can_reference_itself()
        {
            var diagram = Build([Column("node", "id"), Column("node", "parent_id", true)], [Key("fk_node", "node", "parent_id", "node", "id")]);

            Assert.Equal(["fk_node: smoke.node(parent_id) > smoke.node(id)"], Keys(diagram));
        }

        // A key made before its target table (foreign_key_checks off) keeps the spelling it was written with: the server still
        // enforces it, and the line ends at the drawn columns, spelled as the tables have them.
        [Fact]
        public void A_key_written_in_another_case_than_its_columns_is_drawn_with_the_columns_spelling()
        {
            var diagram = Build([Column("child", "ParentId"), Column("parent", "id")], [Key("fk_late", "child", "parentid", "parent", "ID")]);

            Assert.Equal(["fk_late: smoke.child(ParentId) > smoke.parent(id)"], Keys(diagram));
        }

        // Without case, but not without accents: a column named like another but with an accent is another column.
        [Fact]
        public void A_key_column_that_differs_by_an_accent_is_not_found()
        {
            var diagram = Build([Column("child", "cafe_id"), Column("parent", "id")], [Key("fk_cafe", "child", "café_id", "parent", "id")]);

            Assert.Empty(diagram.ForeignKeys);
        }

        // With lower_case_table_names 0 the server tells these apart, and so does the diagram.
        [Fact]
        public void Names_that_differ_only_in_case_or_accent_are_different_tables()
        {
            var diagram = Build(
                [Column("Film", "id"), Column("film", "id"), Column("cafe", "id"), Column("café", "id")],
                [Key("fk_1", "film", "id", "Film", "id"), Key("fk_2", "film", "id", "FILM", "id"), Key("fk_3", "café", "id", "cafe", "id"), Key("fk_4", "cafe", "id", "CAFÉ", "id")]);

            Assert.Equal(["Film", "film", "cafe", "café"], diagram.Tables.Select(table => table.Name));
            Assert.Equal(["fk_1: smoke.film(id) > smoke.Film(id)", "fk_3: smoke.café(id) > smoke.cafe(id)"], Keys(diagram));
        }

        // With lower_case_table_names 1 or 2 the server compares names in lower case; the key ends at the table's own spelling.
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void Without_case_a_key_finds_its_table_however_it_is_written(long lowerCaseNames)
        {
            var diagram = Build(
                [Column("Parent", "id"), Column("child", "parent_id")],
                [Key("fk_parent", "child", "parent_id", "PARENT", "id", toSchema: "smoke"), Key("fk_elsewhere", "child", "parent_id", "Parent", "id", toSchema: "smoké")],
                lowerCaseNames, "Smoke");

            Assert.Equal(["fk_parent: Smoke.child(parent_id) > Smoke.Parent(id)"], Keys(diagram));
        }

        // MariaDB's information_schema calls these names equal to smoke; the server doesn't.
        [Theory]
        [InlineData("other")]
        [InlineData("Smoke")]
        [InlineData("smoké")]
        public void A_key_to_another_database_is_left_out(string toSchema)
        {
            var diagram = Build([Column("parent", "id"), Column("child", "parent_id")],
                [Key("fk", "child", "parent_id", "parent", "id", toSchema)]);

            Assert.Empty(diagram.ForeignKeys);
        }

        // The user may not see a column of the key, or its table isn't drawn or doesn't exist (made with foreign_key_checks off).
        [Fact]
        public void A_key_with_an_end_that_isnt_drawn_is_left_out()
        {
            var diagram = Build(
                [Column("parent", "code"), Column("child", "parent_id"), Column("child", "pcode")],
                [Key("fk_hidden_to", "child", "parent_id", "parent", "id"), Key("fk_hidden_from", "child", "secret", "parent", "code"),
                 Key("fk_ghost", "child", "parent_id", "ghost", "id"), Key("fk_code", "child", "pcode", "parent", "code")]);

            Assert.Equal(["fk_code: smoke.child(pcode) > smoke.parent(code)"], Keys(diagram));
        }

        [Fact]
        public void An_empty_database_has_an_empty_diagram()
        {
            var diagram = Build([], []);

            Assert.Empty(diagram.Tables);
            Assert.Empty(diagram.ForeignKeys);
            Assert.False(diagram.Truncated);
        }
    }
}

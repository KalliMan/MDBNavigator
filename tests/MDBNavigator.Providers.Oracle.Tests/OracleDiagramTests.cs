using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // The limits, and which keys are drawn. The queries themselves are tested in the API tests (OracleDiagramTests).
    public class OracleDiagramTests
    {
        private const string Schema = "SMOKE";

        private static OracleColumnRow Column(string table, string name, bool nullable = false)
            => new() { TableName = table, ColumnName = name, DataType = "NUMBER", Precision = 10, Scale = 0, Nullable = nullable ? "Y" : "N" };

        private static OracleDiagramKeyRow PrimaryKey(string name, string table, string column, string type = "P")
            => new() { Name = name, TableName = table, Type = type, ColumnName = column };

        private static OracleDiagramKeyRow ForeignKey(string name, string table, string column, string target, string targetOwner = Schema)
            => new() { Name = name, TableName = table, Type = "R", ColumnName = column, TargetOwner = targetOwner, TargetName = target };

        private static List<string> Names(int count) => Enumerable.Range(1, count).Select(t => $"T{t:0000}").ToList();

        private static List<OracleColumnRow> Columns(IEnumerable<string> tables, int columns)
            => tables.SelectMany(table => Enumerable.Range(1, columns).Select(c => Column(table, $"C{c}"))).ToList();

        // The tables are those of the rows, in their order.
        private static DatabaseDiagram Build(IReadOnlyList<OracleColumnRow> columns, params OracleDiagramKeyRow[] keys)
            => OracleDiagram.Build(Schema, columns.Select(row => row.TableName).Distinct().ToList(), columns, keys);

        private static string[] Keys(DatabaseDiagram diagram) => diagram.ForeignKeys
            .Select(key => $"{key.Name}: {key.FromSchema}.{key.FromTable}({string.Join(',', key.FromColumns)}) > {key.ToSchema}.{key.ToTable}({string.Join(',', key.ToColumns)})").ToArray();

        [Fact]
        public void A_schema_at_the_limits_is_whole()
        {
            var diagram = Build(Columns(Names(200), 100));

            Assert.Equal(OracleDiagram.MaxTables, diagram.Tables.Count);
            Assert.All(diagram.Tables, table => Assert.Equal(100, table.Columns.Count));
            Assert.All(diagram.Tables, table => Assert.Equal(Schema, table.Schema));
            Assert.False(diagram.Truncated);
        }

        [Fact]
        public void The_first_200_tables_stay_with_the_keys_between_them()
        {
            var diagram = Build(Columns(Names(201), 1),
                PrimaryKey("PK_1", "T0001", "C1"), PrimaryKey("PK_201", "T0201", "C1"),
                ForeignKey("FK_1", "T0200", "C1", "PK_1"), ForeignKey("FK_2", "T0001", "C1", "PK_201"), ForeignKey("FK_3", "T0201", "C1", "PK_1"));

            Assert.Equal(200, diagram.Tables.Count);
            Assert.Equal("T0200", diagram.Tables[^1].Name);
            Assert.Equal(["FK_1: SMOKE.T0200(C1) > SMOKE.T0001(C1)"], Keys(diagram));
            Assert.True(diagram.Truncated);
        }

        // 1,000 columns a table: the row after the limit is the 21st table's first one, or the 20th's last one. The last row's table is dropped,
        // and so is every table after it (in the second case the 21st got no rows at all).
        [Theory]
        [InlineData(0, 20)]
        [InlineData(1, 20)]
        public void A_table_the_column_limit_cuts_is_left_out_whole(int columnsOfAnEarlierTable, int drawn)
        {
            var tables = Names(21);
            var rows = Columns(["A"], columnsOfAnEarlierTable).Concat(Columns(tables, 1_000)).Take(OracleDiagram.MaxColumnRows + 1).ToList();
            if (columnsOfAnEarlierTable > 0)
            {
                tables.Insert(0, "A");
            }

            var diagram = OracleDiagram.Build(Schema, tables, rows, []);

            Assert.Equal(tables.Take(drawn), diagram.Tables.Select(table => table.Name));
            Assert.Equal(columnsOfAnEarlierTable + (drawn - columnsOfAnEarlierTable) * 1_000, diagram.Tables.Sum(table => table.Columns.Count));
            Assert.True(diagram.Truncated);
        }

        [Fact]
        public void Columns_have_their_type_and_only_the_primary_key_is_marked()
        {
            var diagram = Build([Column("PAIR", "A"), Column("PAIR", "B"), Column("PAIR", "CODE", nullable: true), Column("PAIR", "OTHER")],
                PrimaryKey("PK", "PAIR", "B"), PrimaryKey("PK", "PAIR", "A"), PrimaryKey("UQ", "PAIR", "CODE", "U"), ForeignKey("FK", "PAIR", "OTHER", "UQ"));

            var columns = diagram.Tables[0].Columns;
            Assert.All(columns, column => Assert.Equal("NUMBER(10)", column.DataType));
            Assert.Equal([true, true, false, false], columns.Select(column => column.IsPrimaryKey));
            Assert.Equal([false, false, true, false], columns.Select(column => column.IsNullable));
        }

        [Fact]
        public void A_key_over_several_columns_is_one_key_in_its_own_order()
        {
            var diagram = Build([Column("CHILD", "X"), Column("CHILD", "Y"), Column("PARENT", "A"), Column("PARENT", "B")],
                ForeignKey("FK_PAIR", "CHILD", "Y", "UQ_PAIR"), ForeignKey("FK_PAIR", "CHILD", "X", "UQ_PAIR"),
                PrimaryKey("UQ_PAIR", "PARENT", "A", "U"), PrimaryKey("UQ_PAIR", "PARENT", "B", "U"));

            Assert.Equal(["FK_PAIR: SMOKE.CHILD(Y,X) > SMOKE.PARENT(A,B)"], Keys(diagram));
        }

        [Fact]
        public void A_table_can_reference_itself()
        {
            var diagram = Build([Column("NODE", "ID"), Column("NODE", "PARENT_ID", true)], PrimaryKey("PK", "NODE", "ID"), ForeignKey("FK", "NODE", "PARENT_ID", "PK"));

            Assert.Equal(["FK: SMOKE.NODE(PARENT_ID) > SMOKE.NODE(ID)"], Keys(diagram));
        }

        [Fact]
        public void Names_that_differ_only_in_case_are_different()
        {
            var diagram = Build([Column("FILM", "ID"), Column("FILM", "id"), Column("Film", "ID")],
                PrimaryKey("PK", "FILM", "ID"), PrimaryKey("pk", "Film", "ID"), ForeignKey("FK", "FILM", "id", "pk"));

            Assert.Equal(["FILM", "Film"], diagram.Tables.Select(table => table.Name));
            Assert.Equal([true, false], diagram.Tables[0].Columns.Select(column => column.IsPrimaryKey));
            Assert.Equal(["FK: SMOKE.FILM(id) > SMOKE.Film(ID)"], Keys(diagram));
        }

        // In turn: to another schema, where a key can have the same name as one here; to a table that isn't drawn; to one the user may not
        // see, whose key isn't among the rows; from and to an attribute of an object column.
        [Fact]
        public void A_key_with_an_end_that_is_not_drawn_is_left_out()
        {
            var diagram = Build([Column("PARENT", "ID"), Column("CHILD", "P"), Column("CHILD", "HOME")],
                PrimaryKey("PK", "PARENT", "ID"), PrimaryKey("PK_MV", "SOME_MV", "ID"), PrimaryKey("PK_HOME", "CHILD", "\"HOME\".\"STREET\""),
                ForeignKey("FK_ELSEWHERE", "CHILD", "P", "PK", "OTHER"), ForeignKey("FK_MV", "CHILD", "P", "PK_MV"), ForeignKey("FK_HIDDEN", "CHILD", "P", "PK_HIDDEN"),
                ForeignKey("FK_STREET", "CHILD", "\"HOME\".\"STREET\"", "PK"), ForeignKey("FK_TO_STREET", "CHILD", "P", "PK_HOME"), ForeignKey("FK", "CHILD", "P", "PK"));

            Assert.Equal(["FK: SMOKE.CHILD(P) > SMOKE.PARENT(ID)"], Keys(diagram));
            Assert.DoesNotContain(diagram.Tables[1].Columns, column => column.IsPrimaryKey);
        }
    }
}

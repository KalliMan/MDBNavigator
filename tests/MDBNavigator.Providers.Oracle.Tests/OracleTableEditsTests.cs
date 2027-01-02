using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using System.Text;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // The statements Apply runs and the review script shows.
    public class OracleTableEditsTests
    {
        private static OracleColumnRow Row(string name, string dataType, string nullable = "Y", int? scale = null, string? isVirtual = "NO", string? identity = null)
            => new() { ColumnName = name, DataType = dataType, Nullable = nullable, Scale = scale, Precision = scale is null ? null : 10, CharLength = 20, DataLength = 20, CharUsed = "B", IsVirtual = isVirtual, DefaultLength = isVirtual == "YES" ? 5 : null, IdentityType = identity };

        // ID key, NAME varchar2, PRICE number(10,2), DOC clob, WIDE nvarchar2, J json, G virtual.
        private static OracleEditTable Table(string charset = "AL32UTF8", string[]? key = null) => new("SHOP", "ITEMS", new OracleEditTableRow { Temporary = "N", External = "NO", ReadOnly = "NO" },
            [Row("G", "NUMBER", isVirtual: "YES"), Row("ID", "NUMBER", "N"), Row("NAME", "VARCHAR2"), Row("PRICE", "NUMBER", scale: 2), Row("DOC", "CLOB"), Row("WIDE", "NVARCHAR2"), Row("J", "JSON"), Row("FIXED", "CHAR", "N")],
            (key ?? ["ID"]).Select((name, i) => new OracleEditKeyRow { Name = name, Position = i + 1, Status = "ENABLED" }).ToList(), charset);

        private static CellChange Cell(string column, string? value, string? original = null) => new() { Column = column, Value = value, Original = original };
        private static TableChange Insert(params CellChange[] cells) => new() { Kind = TableChangeKind.Insert, Cells = cells };
        private static TableChange Update(string key, params CellChange[] cells) => new() { Kind = TableChangeKind.Update, Key = [key], Cells = cells };
        private static TableChange Delete(string key) => new() { Kind = TableChangeKind.Delete, Key = [key], Cells = [] };

        private static string Refusal(OracleEditTable table, params TableChange[] changes) => Assert.Throws<InvalidScriptException>(() => OracleTableEdits.Validate(table, changes)).Message;

        [Fact]
        public void Deletes_come_first_then_updates_then_inserts()
        {
            var statements = OracleTableEdits.Statements(Table(), [Insert(Cell("ID", "1")), Update("2", Cell("PRICE", "1", "2.00")), Delete("1")], literals: false);

            Assert.Equal([2, 1, 0], statements.Select(s => s.ChangeIndex));
            // Without a semicolon, which Oracle before 23 refuses.
            Assert.Equal("DELETE FROM SHOP.ITEMS\nWHERE ID = TO_NUMBER(:p0)", statements[0].Sql);
            Assert.Equal("UPDATE SHOP.ITEMS SET PRICE = TO_NUMBER(:p0)\nWHERE ID = TO_NUMBER(:p1)\n  AND PRICE = TO_NUMBER(:p2)", statements[1].Sql);
            Assert.Equal(["1", "2", "2"], statements[1].Parameters.Select(p => (string)p.Value));
            Assert.Equal("INSERT INTO SHOP.ITEMS (ID)\nVALUES (TO_NUMBER(:p0))", statements[2].Sql);
        }

        [Fact]
        public void The_script_has_the_same_statements_with_literals_and_commits()
            => Assert.Equal("""
                -- 3 change(s) to ITEMS. Apply runs them in one transaction.
                -- Apply also undoes everything when an UPDATE or a DELETE finds no row, because the row was changed or deleted since it was loaded.
                -- This script doesn't check that: it commits all the same.

                DELETE FROM ITEMS
                WHERE ID = 3;

                UPDATE ITEMS SET NAME = 'it''s', DOC = TO_CLOB('a' || CHR(10)), WIDE = NULL
                WHERE ID = 1
                  AND NAME IS NULL
                  AND SYS.DBMS_LOB.GETLENGTH(DOC) = 0
                  AND WIDE = N'x';

                INSERT INTO ITEMS (ID, J)
                VALUES (2, JSON(TO_CLOB('{}')));

                COMMIT;
                """.ReplaceLineEndings("\n"),
                OracleTableEdits.Script(Table(), [Insert(Cell("ID", "2"), Cell("J", "{}")), Update("1", Cell("NAME", "it's"), Cell("DOC", "a\n", ""), Cell("WIDE", null, "x")), Delete("3")]));

        [Fact]
        public void Every_changed_row_is_locked_with_the_same_conditions_and_a_time_limit()
        {
            var locks = OracleTableEdits.Locks(Table(), [Insert(), Update("1", Cell("NAME", "b", "a"), Cell("J", "{}", "[]")), Delete("3")], 5);

            Assert.Equal([2, 1], locks.Select(s => s.ChangeIndex));
            Assert.Equal("SELECT 1\nFROM SHOP.ITEMS\nWHERE ID = TO_NUMBER(:p0)\nFOR UPDATE WAIT 5", locks[0].Sql);
            Assert.Equal("SELECT 1, CASE WHEN J IS NULL OR SYS.DBMS_LOB.COMPARE(JSON_SERIALIZE(J RETURNING CLOB), JSON_SERIALIZE(J RETURNING CLOB EXTENDED)) = 0 THEN 1 ELSE 0 END\nFROM SHOP.ITEMS\n"
                + "WHERE ID = TO_NUMBER(:p0)\n  AND NAME = :p1\n  AND SYS.DBMS_LOB.COMPARE(JSON_SERIALIZE(J RETURNING CLOB), :p2) = 0\nFOR UPDATE WAIT 5", locks[1].Sql);
            Assert.Equal(["J"], locks[1].JsonColumns);
            Assert.Equal("LOCK TABLE SHOP.ITEMS IN ROW EXCLUSIVE MODE WAIT 5", OracleTableEdits.TableLock(Table(), 5));
        }

        // Apply looks at the JSON when it locks the row. A script has no lock, so its UPDATE looks itself, and not where nothing would be lost.
        [Fact]
        public void The_script_leaves_JSON_that_Apply_does_not_overwrite()
        {
            TableChange[] changes = [Update("1", Cell("J", "{}", "[]")), Update("2", Cell("J", null, "[]"))];

            var script = OracleTableEdits.Script(Table(), changes);

            Assert.Contains("-- An UPDATE of JSON also finds no row when the stored JSON has dates, binary data or floating-point numbers", script);
            Assert.Contains("WHERE ID = 1\n  AND SYS.DBMS_LOB.COMPARE(JSON_SERIALIZE(J RETURNING CLOB), TO_CLOB('[]')) = 0\n"
                + "  AND CASE WHEN J IS NULL OR SYS.DBMS_LOB.COMPARE(JSON_SERIALIZE(J RETURNING CLOB), JSON_SERIALIZE(J RETURNING CLOB EXTENDED)) = 0 THEN 1 ELSE 0 END = 1;", script);
            Assert.Contains("WHERE ID = 2\n  AND SYS.DBMS_LOB.COMPARE(JSON_SERIALIZE(J RETURNING CLOB), TO_CLOB('[]')) = 0;", script);
            Assert.All(OracleTableEdits.Statements(Table(), changes, literals: false), statement => Assert.DoesNotContain("EXTENDED", statement.Sql));
        }

        // A row that is there, and whose real key isn't the shown one.
        [Fact]
        public void The_shown_keys_are_compared_with_the_real_ones()
        {
            var check = OracleTableEdits.WrongKeys(Table(key: ["ID", "NAME"]), [("AAA", ["1", "a"]), ("AAB", ["2", "b"])]);

            Assert.Equal("""
                SELECT COUNT(*)
                FROM SHOP.ITEMS
                WHERE ROWID IN (:p0, :p1)
                  AND NOT (ROWID = :p0 AND ID = TO_NUMBER(:p2) AND NAME = :p3
                  OR ROWID = :p1 AND ID = TO_NUMBER(:p4) AND NAME = :p5)
                """.ReplaceLineEndings("\n"), check.Sql);
            Assert.Equal(["AAA", "AAB", "1", "a", "2", "b"], check.Parameters.Select(p => p.Value));
        }

        [Fact]
        public void Only_a_new_moment_in_a_region_is_looked_up()
        {
            var table = new OracleEditTable("S", "T", new OracleEditTableRow { Temporary = "N", External = "NO" }, [Row("ID", "NUMBER", "N"), Row("Z", "TIMESTAMP(6) WITH TIME ZONE", scale: 6)],
                [new OracleEditKeyRow { Name = "ID", Position = 1, Status = "ENABLED" }], "AL32UTF8");

            var moments = OracleTableEdits.InRegions(table, [Insert(Cell("ID", "1"), Cell("Z", "2026-01-05 10:00:00 +01:00")), Update("2", Cell("Z", "2026-01-05 10:00:00 Europe/Berlin", "2026-01-05 10:00:00 CET")), Delete("3")]);

            Assert.Equal([(1, "Z", "2026-01-05 10:00:00.0 Europe/Berlin")], moments);
        }

        // The first column may be a virtual one, which takes no value, not even DEFAULT.
        [Fact]
        public void An_insert_without_values_takes_the_defaults()
            => Assert.Equal("INSERT INTO SHOP.ITEMS (ID)\nVALUES (DEFAULT)", OracleTableEdits.Statements(Table(), [Insert()], literals: false).Single().Sql);

        [Fact]
        public void An_empty_text_becomes_NULL_and_a_loaded_one_stays()
        {
            var cell = OracleTableEdits.EmptyAsNull([Update("1", Cell("DOC", "", ""))]).Single().Cells.Single();
            Assert.Null(cell.Value);
            Assert.Equal("", cell.Original);
        }

        [Fact]
        public void NULL_is_refused_where_the_column_does_not_allow_it()
        {
            Assert.Equal("Change 1: the column \"ID\" doesn't allow NULL.", Refusal(Table(), Insert(Cell("ID", null))));
            Assert.Equal("Change 1: the column \"FIXED\" doesn't allow NULL, and to Oracle an empty text is NULL.", Refusal(Table(), Update("1", Cell("FIXED", null, "x"))));
        }

        [Fact]
        public void A_change_that_cannot_be_made_is_refused_with_its_number()
        {
            Assert.Contains("the database computes it", Refusal(Table(), Delete("1"), Update("2", Cell("G", "1", "2"))));
            Assert.StartsWith("Change 2: ", Refusal(Table(), Delete("1"), Update("2", Cell("G", "1", "2"))));
            Assert.Equal("Change 1: the value for \"PRICE\" can't be saved as it was typed: NUMBER(10,2) keeps 2 decimal places, and the value has more.", Refusal(Table(), Insert(Cell("PRICE", "1.234"))));
            Assert.StartsWith("Change 1: ", Refusal(Table(), Delete("x")));
            Assert.StartsWith("Change 1: ", Refusal(Table(), Delete("")));
            Assert.StartsWith("Change 1: ", Refusal(Table(), Update("1", Cell("NAME", "a", ""))));
        }

        // A CHAR is filled up with blanks.
        [Fact]
        public void A_key_that_another_change_gives_is_found_however_it_is_typed()
        {
            var table = Table(key: ["FIXED"]);
            Assert.StartsWith("Change 1: it gives the row the key of the row in change 2.", Refusal(table, Update("a  ", Cell("FIXED", "b ", "a  ")), Update("b  ", Cell("PRICE", "1"))));
            Assert.StartsWith("Change 1: it gives the row the key of the row in change 2.", Refusal(Table(), Update("1", Cell("ID", "2.0", "1")), Update("2", Cell("PRICE", "1"))));
        }

        [Fact]
        public void Only_what_goes_through_the_servers_own_character_set_is_looked_at()
        {
            TableChange[] changes = [Insert(Cell("NAME", "aé😀é"), Cell("WIDE", "Ā"), Cell("J", "[\"ß\"]"), Cell("PRICE", "1"))];

            Assert.Empty(OracleTableEdits.DoubtfulCharacters(Table(), changes));
            Assert.Equal("é😀ß", string.Concat(OracleTableEdits.DoubtfulCharacters(Table("WE8MSWIN1252"), changes)));
            OracleTableEdits.RefuseLost(Table("WE8MSWIN1252"), changes, new HashSet<Rune>());
            Assert.Equal("Change 1: the value for \"NAME\" can't be saved as it was typed: it has a character that the server's character set (WE8MSWIN1252) doesn't have.",
                Assert.Throws<InvalidScriptException>(() => OracleTableEdits.RefuseLost(Table("WE8MSWIN1252"), changes, new HashSet<Rune> { new(0x1F600) })).Message);
        }
    }
}

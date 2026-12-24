using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.Abstractions.Tests
{
    // The rules of Edit Data that every database type has, and their words: the user reads these, so they are compared to the letter.
    // What each provider adds, and that it calls them, is in its own tests.
    public class TableChangeRulesTests
    {
        private static CellChange Cell(string column, string? value = "1") => new() { Column = column, Value = value };
        private static TableChange Insert(params CellChange[] cells) => new() { Kind = TableChangeKind.Insert, Cells = cells };
        private static TableChange Update(string[]? key, params CellChange[] cells) => new() { Kind = TableChangeKind.Update, Key = key, Cells = cells };
        private static TableChange Delete(string[]? key, params CellChange[] cells) => new() { Kind = TableChangeKind.Delete, Key = key, Cells = cells };

        private static string Refused(Action check) => Assert.Throws<InvalidScriptException>(check).Message;

        [Fact]
        public void A_table_without_a_key_or_with_a_reason_of_its_own_is_refused()
        {
            Assert.Equal("The table has no primary key, so its rows can't be changed here.", Refused(() => TableChangeRules.CheckTable(0, null)));
            // The provider's reason comes first, with a key or without.
            Assert.Equal("Its own reason.", Refused(() => TableChangeRules.CheckTable(0, "Its own reason.")));
            Assert.Equal("Its own reason.", Refused(() => TableChangeRules.CheckTable(2, "Its own reason.")));
            TableChangeRules.CheckTable(1, null);
        }

        [Fact]
        public void Only_an_update_or_a_delete_has_a_key_and_a_whole_one()
        {
            Assert.Equal("Change 1: a key is only for updates and deletes.", Refused(() => TableChangeRules.CheckKey(0, new TableChange { Kind = TableChangeKind.Insert, Key = ["1"], Cells = [] }, 1)));
            Assert.Equal("Change 2: an update or delete needs the row's key.", Refused(() => TableChangeRules.CheckKey(1, Update(null, Cell("a")), 1)));
            Assert.Equal("Change 3: an update or delete needs the row's key.", Refused(() => TableChangeRules.CheckKey(2, Delete(null), 1)));
            Assert.Equal("Change 1: the key has 2 values, the table's key has 1.", Refused(() => TableChangeRules.CheckKey(0, Delete(["1", "2"]), 1)));
            Assert.Equal("Change 1: the key has 0 values, the table's key has 2.", Refused(() => TableChangeRules.CheckKey(0, Delete([]), 2)));
            // A request can leave a value out, whatever the type says.
            Assert.Equal("Change 1000: a key value can't be missing.", Refused(() => TableChangeRules.CheckKey(999, Delete(["1", null!]), 2)));

            TableChangeRules.CheckKey(0, Insert(Cell("a")), 1);
            TableChangeRules.CheckKey(0, Update(["1", "2"], Cell("a")), 2);
        }

        [Fact]
        public void A_cell_names_a_column_that_exists_can_be_changed_and_is_named_once()
        {
            var columns = new Dictionary<string, string?>(StringComparer.Ordinal) { ["a"] = null, ["A"] = null, ["made"] = "the database computes it" };
            var named = new HashSet<string>(StringComparer.Ordinal);
            string Check(string column) => Refused(() => TableChangeRules.CheckColumn(4, Cell(column), columns, reason => reason, named));

            Assert.Equal("Change 5: the column \"b\" does not exist.", Check("b"));
            Assert.Equal("Change 5: the column \"made\" can't be changed (the database computes it).", Check("made"));
            Assert.Null(TableChangeRules.CheckColumn(4, Cell("a"), columns, reason => reason, named));
            Assert.Equal("Change 5: the column \"a\" appears twice.", Check("a"));
            // Exact names: a database can have both.
            Assert.Null(TableChangeRules.CheckColumn(4, Cell("A"), columns, reason => reason, named));
            // A column that can't be changed says so, however often it is named.
            Assert.Equal("Change 5: the column \"made\" can't be changed (the database computes it).", Check("made"));
        }

        [Fact]
        public void An_update_changes_something_and_a_delete_brings_no_values()
        {
            Assert.Equal("Change 1: an update must change at least one column.", Refused(() => TableChangeRules.CheckCellCount(0, Update(["1"]))));
            Assert.Equal("Change 2: a delete has no column values.", Refused(() => TableChangeRules.CheckCellCount(1, Delete(["1"], Cell("a")))));

            TableChangeRules.CheckCellCount(0, Insert());
            TableChangeRules.CheckCellCount(0, Update(["1"], Cell("a")));
            TableChangeRules.CheckCellCount(0, Delete(["1"]));
        }

        [Fact]
        public void A_refused_value_names_its_change_and_column()
        {
            Assert.Equal("Change 3: the value for \"price\" can't be saved as it was typed: it has more than 2 digits after the point.",
                TableChangeRules.NotAsTyped(2, "price", "it has more than 2 digits after the point").Message);
            Assert.Equal("Change 3: the loaded value of \"price\" isn't one this column can have.", TableChangeRules.NotLoaded(2, "price").Message);
        }

        // A key of two columns, a and b; any other name is a column outside the key. The form of a value: without the zeros in front, as a
        // provider's number would be.
        private static string? TakenKey(params TableChange[] changes)
        {
            try
            {
                TableChangeRules.RefuseTakenKeys(changes, ["a", "b"], name => name, (_, _, value) => value.TrimStart('0'), (_, value) => value.TrimStart('0'));
                return null;
            }
            catch (InvalidScriptException ex)
            {
                return ex.Message;
            }
        }

        [Fact]
        public void An_update_may_not_take_the_key_another_updated_row_was_loaded_with()
        {
            const string refused = "Change 1: it gives the row the key of the row in change 2. Apply one of the two first, then the other.";

            Assert.Equal(refused, TakenKey(Update(["1", "x"], Cell("a", "2")), Update(["2", "x"], Cell("b", "y"))));
            // In the form the provider gives, typed and loaded.
            Assert.Equal(refused, TakenKey(Update(["1", "x"], Cell("a", "02")), Update(["002", "x"], Cell("b", "y"))));
            // The other way round the second one is named.
            Assert.Equal("Change 2: it gives the row the key of the row in change 1. Apply one of the two first, then the other.",
                TakenKey(Update(["2", "x"], Cell("b", "y")), Update(["1", "x"], Cell("a", "2"))));
        }

        [Fact]
        public void Other_keys_are_not_taken()
        {
            // Its own key, written again; a key nobody was loaded with; the key of a deleted row; a key that only looks the same joined.
            Assert.Null(TakenKey(Update(["1", "x"], Cell("a", "1")), Update(["2", "x"], Cell("b", "y"))));
            Assert.Null(TakenKey(Update(["1", "x"], Cell("a", "3")), Update(["2", "x"], Cell("b", "y"))));
            Assert.Null(TakenKey(Update(["1", "x"], Cell("a", "2")), Delete(["2", "x"])));
            Assert.Null(TakenKey(Update(["1", "bc"], Cell("a", "1b"), Cell("b", "c")), Update(["1", "bc"], Cell("a", "9"))));
            // A key column set to NULL keeps the loaded value here: the provider has refused it or lets the database do so.
            Assert.Null(TakenKey(Update(["1", "x"], Cell("a", null)), Update(["2", "x"], Cell("b", "y"))));
            // No cell of the key: nothing to compare, also when two changes name one row.
            Assert.Null(TakenKey(Update(["1", "x"], Cell("v", "x")), Update(["1", "x"], Cell("v", "y"))));
            Assert.Null(TakenKey());
        }
    }
}

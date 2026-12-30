using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Workbench.Application.TableCopy;

namespace MDBNavigator.API.Tests
{
    // The order of the tables of a copy, and why a Replace is refused. No database.
    public class TableCopyOrderTests
    {
        private static TableSetKey Key(string from, string to, string fromSchema = "public", string toSchema = "public") => new(fromSchema, from, toSchema, to);

        private static TableCopyOrder Order(string[] tables, params TableSetKey[] keys)
            => TableCopyOrder.Of("public", tables, new TableSetKeys { IgnoreCase = false, Keys = keys });

        private static string[] Names(TableCopyOrder order, string[] tables) => order.Places.Select(place => tables[place]).ToArray();

        [Fact]
        public void Without_keys_the_order_is_the_requests()
        {
            var order = Order(["c", "a", "b"]);

            Assert.Equal([0, 1, 2], order.Places);
            Assert.Empty(order.Circles);
            Assert.Empty(order.FromOutside);
        }

        [Fact]
        public void A_chain_given_backwards()
        {
            string[] tables = ["child", "parent", "grandparent"];
            var order = Order(tables, Key("child", "parent"), Key("parent", "grandparent"));

            Assert.Equal(["grandparent", "parent", "child"], Names(order, tables));
        }

        [Fact]
        public void A_diamond()
        {
            string[] tables = ["bottom", "right", "left", "top"];
            var order = Order(tables, Key("bottom", "left"), Key("bottom", "right"), Key("left", "top"), Key("right", "top"));

            Assert.Equal(["top", "right", "left", "bottom"], Names(order, tables));
        }

        [Fact]
        public void A_table_that_refers_to_itself_is_no_circle()
        {
            var order = Order(["a", "b"], Key("a", "a"), Key("a", "b"));

            Assert.Equal([1, 0], order.Places);
            Assert.Empty(order.Circles);
        }

        [Fact]
        public void A_circle_with_a_child_and_a_parent()
        {
            // child -> store <-> staff -> parent
            string[] tables = ["child", "store", "staff", "parent"];
            var order = Order(tables, Key("child", "store"), Key("store", "staff"), Key("staff", "store"), Key("staff", "parent"));

            Assert.Equal(["parent", "store", "staff", "child"], Names(order, tables));
            Assert.Equal(["store", "staff"], Assert.Single(order.Circles));
        }

        // The first waiting table isn't in the circle that it waits for.
        [Fact]
        public void Two_circles_one_behind_the_other()
        {
            string[] tables = ["a", "b", "c", "d"];
            var order = Order(tables, Key("a", "b"), Key("b", "a"), Key("b", "c"), Key("c", "d"), Key("d", "c"));

            Assert.Equal(["c", "d", "a", "b"], Names(order, tables));
            Assert.Equal(2, order.Circles.Count);
            Assert.Equal(["c", "d"], order.Circles[0]);
            Assert.Equal(["a", "b"], order.Circles[1]);
        }

        [Fact]
        public void A_key_from_outside_is_reported_and_a_key_to_outside_isnt()
        {
            var order = Order(["a"], Key("x", "a"), Key("a", "y"), Key("a", "a", fromSchema: "other"));

            Assert.Equal([0], order.Places);
            Assert.Equal([Key("x", "a"), Key("a", "a", fromSchema: "other")], order.FromOutside);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Names_are_compared_as_the_target_does(bool ignoreCase)
        {
            var order = TableCopyOrder.Of("public", ["child", "Parent"],
                new TableSetKeys { IgnoreCase = ignoreCase, Keys = [Key("CHILD", "parent", "PUBLIC", "Public")] });

            Assert.Equal(ignoreCase ? [1, 0] : [0, 1], order.Places);
            Assert.Empty(order.FromOutside);
        }

        [Fact]
        public void Two_names_that_are_one_there()
        {
            var order = TableCopyOrder.Of("public", ["Film", "film", "actor"],
                new TableSetKeys { IgnoreCase = true, Keys = [Key("film", "actor")] });

            Assert.Equal([1, 2, 0], order.Places);
        }

        // ---- ReplaceRefusal ----

        private const string Circle = " refer to each other through foreign keys, so their rows can't be replaced here.";

        [Fact]
        public void Nothing_speaks_against_it() => Assert.Null(ReplaceRefusal.Of(Order(["a", "b"], Key("a", "b"))));

        [Fact]
        public void A_circle_of_two_and_of_three()
        {
            Assert.Equal("store and staff" + Circle, ReplaceRefusal.Of(Order(["store", "staff"], Key("store", "staff"), Key("staff", "store"))));
            Assert.Equal("a, b and c" + Circle, ReplaceRefusal.Of(Order(["a", "b", "c"], Key("a", "b"), Key("b", "c"), Key("c", "a"))));
        }

        private const string Outside = "public.payment refers to customer and isn't picked, so the rows of customer can't be replaced. Pick it too, or leave customer out.";

        [Fact]
        public void A_table_from_outside()
        {
            Assert.Equal(Outside, ReplaceRefusal.Of(Order(["customer"], Key("payment", "customer"))));
            // By schema, then table.
            Assert.Equal(Outside + " 1 more table like this.", ReplaceRefusal.Of(Order(["customer"], Key("a", "customer", "zoo"), Key("payment", "customer"))));
            Assert.Equal(Outside + " 2 more tables like this.",
                ReplaceRefusal.Of(Order(["customer"], Key("rental", "customer"), Key("payment", "customer"), Key("review", "customer"))));
        }

        [Fact]
        public void A_table_with_two_keys_is_counted_once()
            => Assert.Equal(Outside, ReplaceRefusal.Of(Order(["customer", "store"], Key("payment", "customer"), Key("payment", "store"))));

        [Fact]
        public void A_circle_comes_before_a_key_from_outside()
            => Assert.Equal("a and b" + Circle, ReplaceRefusal.Of(Order(["a", "b"], Key("a", "b"), Key("b", "a"), Key("x", "a"))));
    }
}

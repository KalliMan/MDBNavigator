using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Abstractions.Tests
{
    public class SharedTableTests
    {
        private static SharedColumn Column(string name, int? keyPosition = null) => new()
        {
            Name = name, Type = SharedType.Int32, SourceType = "integer", IsNullable = false, KeyPosition = keyPosition
        };

        private static SharedTable Table(SharedColumn[] columns, params LeftOutColumn[] leftOut)
            => new() { Schema = "s", Name = "t", Columns = columns, LeftOut = leftOut };

        [Fact]
        public void The_key_is_in_its_own_order()
        {
            var table = Table([Column("a", 2), Column("b"), Column("c", 1)]);

            Assert.Equal(["c", "a"], table.Key.Select(column => column.Name));
        }

        [Fact]
        public void No_key_is_empty()
        {
            Assert.Empty(Table([Column("a")]).Key);
        }

        [Fact]
        public void A_key_with_a_column_left_out_is_no_key()
        {
            var table = Table([Column("a", 1)], new LeftOutColumn("b", "geometry", "it has no text form", true));

            Assert.Empty(table.Key);
        }

        [Fact]
        public void A_column_left_out_beside_the_key_changes_nothing()
        {
            var table = Table([Column("a", 1)], new LeftOutColumn("b", "geometry", "it has no text form", false));

            Assert.Equal(["a"], table.Key.Select(column => column.Name));
        }
    }
}

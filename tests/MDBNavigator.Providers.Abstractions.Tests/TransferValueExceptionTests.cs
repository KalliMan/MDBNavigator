using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Abstractions.Tests
{
    public class TransferValueExceptionTests
    {
        private static SharedColumn Column(string name, int? keyPosition = null) => new()
        {
            Name = name, Type = SharedType.Text(), SourceType = "text", IsNullable = true, KeyPosition = keyPosition
        };

        private static SharedTable Table(SharedColumn[] columns, params LeftOutColumn[] leftOut)
            => new() { Schema = "s", Name = "t", Columns = columns, LeftOut = leftOut };

        private static readonly SharedColumn Id = Column("id", 1);
        private static readonly SharedColumn Line = Column("line", 2);
        private static readonly SharedColumn Price = Column("price");

        private const string Problem = "it has more than 2 digits after the point";

        private static TransferValueException Refused(SharedTable table, SharedColumn[] columns, string?[]? row, int column = 0)
            => new(table, columns, row, 7, column, Problem);

        [Fact]
        public void The_message_has_no_value_and_no_key()
        {
            var exception = Refused(Table([Id, Price]), [Id, Price], ["424242", "1.505"], 1);

            Assert.Equal($"Row 7, column price: {Problem}.", exception.Message);
            Assert.DoesNotContain("424242", exception.Message);
            Assert.DoesNotContain("1.505", exception.Message);
            Assert.Null(exception.InnerException);
            Assert.Equal("price", exception.Column);
            Assert.Equal(7, exception.Row);
        }

        [Fact]
        public void The_row_is_named_by_its_key()
        {
            var one = Refused(Table([Id, Price]), [Id, Price], ["42", "1.505"], 1);
            // The key's order, not the columns'.
            var two = Refused(Table([Line, Id, Price]), [Line, Id, Price], ["3", "42", "1.505"], 2);

            Assert.Equal($"The row with id = 42, column price: {Problem}. The value is \"1.505\".", one.MessageWithValue);
            Assert.Equal($"The row with id = 42, line = 3, column price: {Problem}. The value is \"1.505\".", two.MessageWithValue);
        }

        [Fact]
        public void Without_a_key_the_number_names_the_row()
        {
            var expected = $"Row 7, column price: {Problem}. The value is \"1.505\".";

            var noKey = Refused(Table([Price]), [Price], ["1.505"]);
            var keyNotRead = Refused(Table([Id, Price]), [Price], ["1.505"]);
            var keyNull = Refused(Table([Id, Price]), [Id, Price], [null, "1.505"], 1);
            var keyLeftOut = Refused(Table([Id, Price], new LeftOutColumn("k", "geometry", "it has no text form", true)),
                [Id, Price], ["42", "1.505"], 1);

            Assert.Equal(expected, noKey.MessageWithValue);
            Assert.Equal(expected, keyNotRead.MessageWithValue);
            Assert.Equal(expected, keyNull.MessageWithValue);
            Assert.Equal(expected, keyLeftOut.MessageWithValue);
        }

        [Fact]
        public void Without_the_row_only_the_number_is_known()
        {
            var exception = Refused(Table([Id, Price]), [Id, Price], null, 1);

            Assert.Equal(exception.Message, exception.MessageWithValue);
        }

        [Fact]
        public void A_null_value_is_not_quoted()
        {
            var exception = Refused(Table([Id, Price]), [Id, Price], ["42", null], 1);

            Assert.Equal($"The row with id = 42, column price: {Problem}.", exception.MessageWithValue);
        }

        [Fact]
        public void Long_values_are_cut()
        {
            var long101 = new string('a', 101);
            var emoji = new string('a', 99) + "\U0001F600" + "b";
            var key = new string('k', 150);

            var plain = Refused(Table([Price]), [Price], [long101]);
            var withEmoji = Refused(Table([Price]), [Price], [emoji]);
            var longKey = Refused(Table([Id, Price]), [Id, Price], [key, "1"], 1);

            Assert.EndsWith($"The value is \"{new string('a', 100)}…\".", plain.MessageWithValue);
            Assert.EndsWith($"The value is \"{new string('a', 99)}…\".", withEmoji.MessageWithValue);
            Assert.StartsWith($"The row with id = {new string('k', 100)}…, column price:", longKey.MessageWithValue);
        }

        [Fact]
        public void The_full_stop_is_not_doubled()
        {
            var exception = new TransferValueException(Table([Price]), [Price], null, 1, 0, "the server says no.");

            Assert.Equal("Row 1, column price: the server says no.", exception.Message);
        }

        [Fact]
        public void The_inner_exception_is_kept()
        {
            var inner = new InvalidOperationException("refused");

            var exception = new TransferValueException(Table([Price]), [Price], null, 1, 0, "refused", inner);

            Assert.Same(inner, exception.InnerException);
        }
    }
}

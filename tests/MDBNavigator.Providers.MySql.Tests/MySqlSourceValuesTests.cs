using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Text;

namespace MDBNavigator.Providers.MySql.Tests
{
    // What the server sends, as shared texts.
    public class MySqlSourceValuesTests
    {
        private static MySqlSourceColumn Column(SharedType type, MySqlSourceForm form, string set = "utf8mb4")
            => new(new SharedColumn { Name = "c", Type = type, SourceType = "x", IsNullable = true }, form, "c")
            {
                CharacterSet = set,
                Check = form is MySqlSourceForm.ConvertedText or MySqlSourceForm.Vector or MySqlSourceForm.Geometry ? "x" : null
            };

        private static (string?, string?, string?) Read(SharedType type, MySqlSourceForm form, byte[]? bytes, string set = "utf8mb4", object? check = null)
            => MySqlSourceValues.Read(Column(type, form, set), bytes, check);

        [Fact]
        public void A_plain_value_is_read_as_its_type()
        {
            Assert.Equal(("1.5", null, "0001.50"), Read(SharedType.Decimal(6, 2), MySqlSourceForm.Plain, "0001.50"u8.ToArray()));
            var (text, problem, shown) = Read(SharedType.Date, MySqlSourceForm.Plain, "0000-00-00"u8.ToArray());
            Assert.Equal((null, "it isn't a date from 0001-01-01 to 9999-12-31", "0000-00-00"), (text, problem, shown));
        }

        [Theory]
        [InlineData("utf8mb4", "F09F9880C3A9")]
        [InlineData("utf8mb3", "F09F9880C3A9")]
        [InlineData("utf16", "D83DDE0000E9")]
        [InlineData("utf16le", "3DD800DEE900")]
        [InlineData("utf32", "0001F600000000E9")]
        public void A_Unicode_text_is_decoded_by_its_character_set(string set, string bytes)
            => Assert.Equal("😀é", Read(SharedType.Text(), MySqlSourceForm.UnicodeText, Convert.FromHexString(bytes), set).Item1);

        [Theory]
        [InlineData("utf8mb3", "61EDA0BD")]
        [InlineData("ucs2", "0061D83D")]
        [InlineData("utf16le", "61003DD8")]
        [InlineData("utf32", "0000006100110000")]
        public void Bytes_that_are_no_character_are_a_problem(string set, string bytes)
        {
            var (text, problem, shown) = Read(SharedType.Text(), MySqlSourceForm.UnicodeText, Convert.FromHexString(bytes), set);

            Assert.Null(text);
            Assert.Equal("it has bytes that are no character of its character set", problem);
            Assert.StartsWith("a�", shown);
        }

        [Fact]
        public void What_the_server_could_not_convert_is_a_problem()
        {
            var bytes = Encoding.UTF8.GetBytes("a?");

            Assert.Equal(("a?", null, "a?"), Read(SharedType.Text(), MySqlSourceForm.ConvertedText, bytes, check: 0L));
            Assert.Equal((null, "it has bytes that are no character of its character set", "a?"), Read(SharedType.Text(), MySqlSourceForm.ConvertedText, bytes, check: 1L));
            Assert.Equal((null, "the server can't check whether all its characters can be converted, because it is longer than the server's max_allowed_packet", "a?"),
                Read(SharedType.Text(), MySqlSourceForm.ConvertedText, bytes, check: 2));
        }

        [Fact]
        public void A_value_that_the_server_did_not_give_is_a_problem_and_not_NULL()
        {
            const string noText = "the server gives no text for it, as it does when the text would be longer than its max_allowed_packet";

            Assert.Equal((null, noText, null), Read(SharedType.Text(), MySqlSourceForm.Vector, null, check: 0L));
            Assert.Equal((null, noText, null), Read(SharedType.Text(), MySqlSourceForm.ConvertedText, null, check: 2L));
            Assert.Equal((null, noText, null), Read(SharedType.Text(), MySqlSourceForm.Geometry, null, check: Convert.FromHexString(Point)));
            Assert.Equal((null, "the server gives NULL for it, although the column doesn't allow that", null), Read(SharedType.Int32, MySqlSourceForm.Plain, null));
        }

        private const string Point = "000000000101000000000000000000F83F00000000000000C0";
        private const string NoNumber = "it has a coordinate that is no number (NaN or infinity)";
        private const string NoPoints = "it has a part without points, or its bytes are no whole geometry";

        // As the servers store them: the SRID, then the well-known binary form. {n} is 0, {x} is NaN.
        [Theory]
        [InlineData(Point, null)]
        [InlineData("E61000000101000000{n}{n}", null)]
        // A line, a polygon with two rings, and several of each.
        [InlineData("00000000010200000002000000{n}{n}{n}{n}", null)]
        [InlineData("0000000001030000000200000001000000{n}{n}02000000{n}{n}{n}{n}", null)]
        [InlineData("000000000104000000020000000101000000{n}{n}0101000000{n}{n}", null)]
        [InlineData("00000000010600000001000000010300000001000000{n}", NoPoints)]
        [InlineData("0000000001060000000100000001030000000100000001000000{n}{n}", null)]
        // An empty collection, and one with an empty one and a point in it.
        [InlineData("00000000010700000000000000", null)]
        [InlineData("000000000107000000020000000107000000000000000101000000{n}{n}", null)]
        // No numbers: NaN, and both infinities.
        [InlineData("000000000101000000{x}{x}", NoNumber)]
        [InlineData("000000000101000000000000000000F07F{n}", NoNumber)]
        [InlineData("000000000101000000{n}000000000000F0FF", NoNumber)]
        [InlineData("00000000010200000002000000{n}{n}{n}{x}", NoNumber)]
        [InlineData("0000000001030000000200000001000000{n}{n}01000000{n}{x}", NoNumber)]
        [InlineData("000000000107000000010000000101000000{x}{x}", NoNumber)]
        // Parts without points.
        [InlineData("00000000010200000000000000", NoPoints)]
        [InlineData("00000000010300000000000000", NoPoints)]
        [InlineData("0000000001030000000100000000000000", NoPoints)]
        [InlineData("00000000010400000000000000", NoPoints)]
        [InlineData("00000000010600000001000000010300000000000000", NoPoints)]
        // Bytes that are too few, too many, in the other order, of no type, or promise more than there is.
        [InlineData("", NoPoints)]
        [InlineData("000000000101000000{n}", NoPoints)]
        [InlineData("000000000101000000{n}{n}00", NoPoints)]
        [InlineData("000000000000000001{n}{n}", NoPoints)]
        [InlineData("0000000001E9030000{n}{n}", NoPoints)]
        [InlineData("000000000102000000FFFFFFFF{n}{n}", NoPoints)]
        [InlineData("000000000107000000FFFFFFFF", NoPoints)]
        public void A_geometry_whose_text_would_not_say_it_is_a_problem(string stored, string? expected)
            => Assert.Equal(expected, MySqlSourceValues.GeometryProblem(Convert.FromHexString(stored.Replace("{n}", "0000000000000000").Replace("{x}", "000000000000F87F"))));

        // A server doesn't have to limit how deep a collection is nested, and a recursion would end the whole app.
        [Fact]
        public void Collections_in_collections_are_read_however_deep_they_are()
        {
            var stored = "00000000" + string.Concat(Enumerable.Repeat("010700000001000000", 1_000_000)) + Point[8..];

            Assert.Null(MySqlSourceValues.GeometryProblem(Convert.FromHexString(stored)));
        }

        [Fact]
        public void Bytes_are_hexadecimal() => Assert.Equal("00FF0A", Read(SharedType.Binary(), MySqlSourceForm.Bytes, [0, 255, 10]).Item1);

        [Theory]
        [InlineData("1", "1970-01-01 00:00:01+00:00")]
        [InlineData("0.000001", "1970-01-01 00:00:00.000001+00:00")]
        [InlineData("1000000000.000001", "2001-09-09 01:46:40.000001+00:00")]
        [InlineData("4294967295.999999", "2106-02-07 06:28:15.999999+00:00")]
        [InlineData("0", null)]
        [InlineData("0.000000", null)]
        public void Seconds_are_a_moment(string seconds, string? expected) => Assert.Equal(expected, MySqlSourceValues.Instant(seconds));

        [Theory]
        [InlineData("", "[]")]
        [InlineData("0000C03F", "[1.5]")]
        [InlineData("0000C03F000000C0CDCCCC3D", "[1.5,-2,0.1]")]
        public void A_vector_is_its_numbers(string hex, string expected) => Assert.Equal(expected, MySqlSourceValues.Vector(hex));
    }
}

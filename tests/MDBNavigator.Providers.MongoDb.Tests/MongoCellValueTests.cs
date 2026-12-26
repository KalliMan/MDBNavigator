using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using static MDBNavigator.Providers.MongoDb.Tests.MongoCellTesting;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The other half of the contract is cellValue.ts in the UI.
    public class MongoCellValueTests
    {
        // As JSON each of these characters takes six. The text itself is read once: a byte and two for each of its characters.
        [Fact]
        public void The_beginning_of_a_document_is_made_without_the_rest_of_its_texts()
        {
            const int length = 4 * 1024 * 1024;
            var text = new string((char)1, length);
            foreach (var value in new BsonValue[] { text, new BsonJavaScript(text), new BsonRegularExpression(text, text) })
            {
                var (cell, allocated) = MongoCellTesting.Read(new BsonDocument("a", value), (reader, type) =>
                {
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    return (MongoCellValue.Read(reader, type, bytesLeft: 1_000), GC.GetAllocatedBytesForCurrentThread() - before);
                });

                Assert.EndsWith("MB in total]", Assert.IsType<string>(cell.Value));
                // A regular expression has two texts.
                Assert.True(allocated < 10L * length, $"{value.BsonType}: {allocated:N0}");
            }
        }

        public static TheoryData<BsonValue, object?, DbTypeCategory?, string> Values => new()
        {
            { BsonNull.Value, null, null, "null" },
            { BsonUndefined.Value, null, null, "undefined" },
            { 5, 5, DbTypeCategory.Number, "int" },
            { 9_007_199_254_740_991, 9_007_199_254_740_991, DbTypeCategory.Number, "long" },
            // JavaScript would round it.
            { 9_007_199_254_740_992, "9007199254740992", DbTypeCategory.Number, "long" },
            { long.MinValue, "-9223372036854775808", DbTypeCategory.Number, "long" },
            { 8.1, 8.1, DbTypeCategory.Number, "double" },
            { double.NaN, "NaN", DbTypeCategory.Number, "double" },
            { double.PositiveInfinity, "Infinity", DbTypeCategory.Number, "double" },
            { new BsonDecimal128(Decimal128.Parse("1.50")), "1.50", DbTypeCategory.Number, "decimal" },
            { true, true, DbTypeCategory.Boolean, "bool" },
            { "text", "text", DbTypeCategory.Text, "string" },
            { new BsonDateTime(0), "1970-01-01T00:00:00.000Z", DbTypeCategory.DateTime, "date" },
            { new BsonDateTime(-62_135_596_800_000), "0001-01-01T00:00:00.000Z", DbTypeCategory.DateTime, "date" },
            { new BsonDateTime(253_402_300_799_999), "9999-12-31T23:59:59.999Z", DbTypeCategory.DateTime, "date" },
            { new BsonDateTime(253_402_300_800_001), "new Date(253402300800001)", DbTypeCategory.DateTime, "date" },
            { new BsonDateTime(long.MinValue), "new Date(-9223372036854775808)", DbTypeCategory.DateTime, "date" },
            { new ObjectId("65a1b2c3d4e5f60718293a4b"), "65a1b2c3d4e5f60718293a4b", DbTypeCategory.Other, "objectId" },
            { new BsonBinaryData(new byte[] { 1, 255 }), "0x01FF", DbTypeCategory.Binary, "binData" },
            { new BsonBinaryData(new Guid("00112233-4455-6677-8899-aabbccddeeff"), GuidRepresentation.Standard), "00112233-4455-6677-8899-aabbccddeeff", DbTypeCategory.Other, "binData" },
            { new BsonTimestamp(5, 1), "Timestamp(5, 1)", DbTypeCategory.Other, "timestamp" },
            { new BsonRegularExpression("^a", "i"), "/^a/i", DbTypeCategory.Other, "regex" },
            { BsonMinKey.Value, "MinKey()", DbTypeCategory.Other, "minKey" },
            { BsonMaxKey.Value, "MaxKey()", DbTypeCategory.Other, "maxKey" },
            { new BsonJavaScript("x => 1"), "x => 1", DbTypeCategory.Text, "javascript" },
            { new BsonJavaScriptWithScope("x", new BsonDocument("a", 1)), """{"$code": "x", "$scope": {"a": 1}}""", DbTypeCategory.Other, "javascriptWithScope" },
            { BsonSymbol.Create("s"), "s", DbTypeCategory.Text, "symbol" },
            { new BsonDocument("a", 1), """{"a": 1}""", DbTypeCategory.Json, "document" },
            { new BsonArray { 1, "b" }, """[1, "b"]""", DbTypeCategory.Json, "array" },
        };

        [Theory]
        [MemberData(nameof(Values), DisableDiscoveryEnumeration = true)]
        public void Every_type_has_a_cell_value_a_name_and_a_category(BsonValue value, object? expected, DbTypeCategory? category, string typeName)
        {
            var cell = Cell(value);

            Assert.Equal(expected, cell.Value);
            Assert.Equal(category, cell.Category);
            Assert.Equal(typeName, MongoCellValue.TypeName(cell.Type));
        }

        [Fact]
        public void The_test_above_has_every_type_of_BSON()
        {
            var tested = Values.Select(row => ((BsonValue)row[0]).BsonType).ToHashSet();

            Assert.Empty(Enum.GetValues<BsonType>().Except(tested).Except([BsonType.EndOfDocument]));
        }

        [Fact]
        public void A_text_that_does_not_fit_keeps_its_beginning()
        {
            var cell = Cell(new string('a', 3_000), bytesLeft: 2_999);

            Assert.Equal(new string('a', 1_000) + "… [cut: 3 KB in total]", cell.Value);
            Assert.Equal(DbTypeCategory.Text, cell.Category);
        }

        [Fact]
        public void A_text_that_fits_is_whole() => Assert.Equal(new string('a', 3_000), Cell(new string('a', 3_000), bytesLeft: 3_000).Value);

        [Fact]
        public void A_small_value_is_whole_even_when_nothing_is_left() => Assert.Equal(new string('a', 1_024), Cell(new string('a', 1_024), bytesLeft: -5).Value);

        [Fact]
        public void A_cut_text_has_no_half_of_a_pair()
        {
            var smile = char.ConvertFromUtf32(0x1F600);

            var cell = Cell("a" + string.Concat(Enumerable.Repeat(smile, 2_000)), bytesLeft: 0);

            Assert.StartsWith("a" + string.Concat(Enumerable.Repeat(smile, 499)) + "… [cut: 8 KB", (string)cell.Value!);
        }

        [Fact]
        public void A_document_that_does_not_fit_keeps_the_beginning_of_its_JSON()
        {
            var value = new BsonDocument("list", new BsonArray(Enumerable.Range(0, 1_000)));

            var text = Assert.IsType<string>(Cell(value, bytesLeft: 5_000).Value);

            Assert.StartsWith("""{"list": [0, 1, 2, """, text);
            Assert.EndsWith("… [cut: 9 KB in total]", text);
            Assert.InRange(text.Length, 1_000, 1_030);
        }

        [Fact]
        public void Bytes_that_do_not_fit_show_only_their_size() =>
            Assert.Equal("[too large to show: 2.0 MB]", Cell(new BsonBinaryData(new byte[2 * 1024 * 1024]), bytesLeft: 1024 * 1024).Value);

        [Fact]
        public void A_value_counts_with_its_size()
        {
            Assert.Equal(8, Cell(5).Bytes);
            Assert.Equal(2_000, Cell(new BsonBinaryData(new byte[2_000])).Bytes);
            Assert.Equal(3, Cell("aü").Bytes);
            Assert.Equal(0, Cell(BsonNull.Value).Bytes);
        }
    }
}

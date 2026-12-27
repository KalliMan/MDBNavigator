using MongoDB.Bson;
using MongoDB.Bson.IO;
using System.Buffers.Binary;
using System.Text;
using static MDBNavigator.Providers.MongoDb.Tests.MongoCellTesting;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    public class MongoJsonTests
    {
        public static TheoryData<BsonValue, string> Values => new()
        {
            { new BsonDocument { { "name", "Fox" }, { "tags", new BsonArray { "a", 1, BsonNull.Value } }, { "in", new BsonDocument() } }, """{"name": "Fox", "tags": ["a", 1, null], "in": {}}""" },
            { new BsonArray(), "[]" },
            { true, "true" },
            { BsonUndefined.Value, """{"$undefined": true}""" },
            // The driver's own writer makes 8.0999999999999996 of it.
            { 8.1, "8.1" },
            { 1.0, "1.0" },
            { new BsonDouble(-0.0), "-0.0" },
            { 1e300, "1E+300" },
            { double.NaN, """{"$numberDouble": "NaN"}""" },
            { double.NegativeInfinity, """{"$numberDouble": "-Infinity"}""" },
            { long.MaxValue, "9223372036854775807" },
            { new BsonDecimal128(Decimal128.Parse("1.50")), """{"$numberDecimal": "1.50"}""" },
            { new ObjectId("65a1b2c3d4e5f60718293a4b"), """{"$oid": "65a1b2c3d4e5f60718293a4b"}""" },
            { new BsonDateTime(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)), """{"$date": "2026-01-02T03:04:05Z"}""" },
            { new BsonDateTime(1), """{"$date": "1970-01-01T00:00:00.001Z"}""" },
            { new BsonDateTime(-62_135_596_800_000), """{"$date": "0001-01-01T00:00:00Z"}""" },
            { new BsonDateTime(253_402_300_800_001), """{"$date": {"$numberLong": "253402300800001"}}""" },
            { new BsonBinaryData(new byte[] { 1, 2, 255 }), """{"$binary": {"base64": "AQL/", "subType": "00"}}""" },
            { new BsonBinaryData(new Guid("00112233-4455-6677-8899-aabbccddeeff"), GuidRepresentation.Standard), """{"$uuid": "00112233-4455-6677-8899-aabbccddeeff"}""" },
            { new BsonTimestamp(5, 1), """{"$timestamp": {"t": 5, "i": 1}}""" },
            { new BsonRegularExpression("^a\\d", "i"), """{"$regularExpression": {"pattern": "^a\\d", "options": "i"}}""" },
            { BsonMinKey.Value, """{"$minKey": 1}""" },
            { BsonMaxKey.Value, """{"$maxKey": 1}""" },
            { new BsonJavaScript("x => 1"), """{"$code": "x => 1"}""" },
            { new BsonJavaScriptWithScope("x", new BsonDocument("a", 1)), """{"$code": "x", "$scope": {"a": 1}}""" },
            { BsonSymbol.Create("s"), """{"$symbol": "s"}""" },
            { "a\"b\\c\n\t\r/" + (char)1 + "<ü" + char.ConvertFromUtf32(0x1F600), "\"a\\\"b\\\\c\\n\\t\\r/\\" + "u0001<ü" + char.ConvertFromUtf32(0x1F600) + "\"" },
        };

        [Theory]
        [MemberData(nameof(Values), DisableDiscoveryEnumeration = true)]
        public void Every_type_has_a_form(BsonValue value, string json) => Assert.Equal(json, Json(value));

        [Fact]
        public void A_preview_is_the_beginning_of_the_text_and_leaves_the_reader_after_the_value()
        {
            var value = new BsonDocument("list", new BsonArray(Enumerable.Range(0, 5_000).Select(i => new BsonDocument("n", i))));

            var preview = Read(value, (reader, type) => MongoJson.Preview(reader, type, 100));

            Assert.Equal(Json(value)[..100], preview);
        }

        [Fact]
        public void As_many_levels_as_a_server_keeps_are_written() => Assert.Equal("{\"0\": " + new string('[', 199) + new string(']', 199) + "}", Nested(levels: 200));

        [Fact]
        public void A_value_with_more_levels_is_refused_and_does_not_overflow_the_stack() => Assert.Throws<FormatException>(() => Nested(levels: 100_000));

        // The JSON of a document with a list in a list in a list. As bytes, because the driver writes no more than 100 levels.
        private static string Nested(int levels)
        {
            // Each of them: its size (4 bytes), then its elements, then a zero. Its only element: the type, the name "0" (2 bytes), and the inner list.
            int Size(int level) => 5 + 8 * (levels - 1 - level);
            var bytes = new byte[Size(0)];
            for (var level = 0; level < levels; level++)
            {
                var place = level * 7;
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(place), Size(level));
                if (level < levels - 1)
                {
                    (bytes[place + 4], bytes[place + 5]) = ((byte)BsonType.Array, (byte)'0');
                }
            }
            using var reader = new BsonBinaryReader(new MemoryStream(bytes));
            var json = new StringBuilder();
            MongoJson.Write(reader, BsonType.Document, json);
            return json.ToString();
        }
    }
}

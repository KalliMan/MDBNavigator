using MongoDB.Bson;
using MongoDB.Bson.IO;
using static MDBNavigator.Providers.MongoDb.Tests.MongoScriptTesting;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What the driver writes, our reader reads back: as mongosh's literals, and in both forms of Extended JSON. The scripts from the tree
    // and a value copied from the grid are such texts. Random documents, the same ones in every run.
    public class MongoRoundTripTests
    {
        [Theory]
        [InlineData(JsonOutputMode.Shell)]
        [InlineData(JsonOutputMode.RelaxedExtendedJson)]
        [InlineData(JsonOutputMode.CanonicalExtendedJson)]
        public void What_the_driver_writes_is_read_back(JsonOutputMode mode)
        {
            var random = new Random(2015);
            var settings = new JsonWriterSettings { OutputMode = mode };
            for (var i = 0; i < 3_000; i++)
            {
                var document = Document(random, depth: 0);

                var text = document.ToJson(settings);
                var read = Assert.Single(Arguments($"({text})")).Value;

                // Bytes, so that a long is no int and -0 no 0.
                Assert.True(Written(document, mode).ToBson().AsSpan().SequenceEqual(read.ToBson()), text);
            }
        }

        // The JSON of a nested document in a result cell, which people paste back into a command.
        [Fact]
        public void What_a_cell_shows_is_read_back()
        {
            var random = new Random(2015);
            for (var i = 0; i < 3_000; i++)
            {
                var document = Document(random, depth: 0);

                var text = MongoCellTesting.Json(document);
                var read = Assert.Single(Arguments($"({text})")).Value;

                Assert.True(Written(document, JsonOutputMode.RelaxedExtendedJson).ToBson().AsSpan().SequenceEqual(read.ToBson()), text);
            }
        }

        // A script of the tree: here nothing at all may change, so a double that is a whole number is written as one, and a day long before
        // the year 0 as its milliseconds.
        [Fact]
        public void What_a_script_of_the_tree_says_is_read_back()
        {
            var random = new Random(2015);
            for (var i = 0; i < 3_000; i++)
            {
                var document = Document(random, depth: 0);

                var text = Literal(document);
                var read = Assert.Single(Arguments($"({text})")).Value;

                Assert.True(document.ToBson().AsSpan().SequenceEqual(read.ToBson()), text);
                Assert.All(text.Split('\n'), line => Assert.DoesNotContain(line, char.IsControl));
            }
        }

        private static string Literal(BsonValue value)
        {
            var text = new System.Text.StringBuilder();
            MongoLiterals.Write(value, text, indent: 0, used: 0);
            return text.ToString();
        }

        // Two things don't survive the short forms, by their nature: a double that is a whole number (1.0) reads as an int, as in mongosh, and
        // in relaxed Extended JSON a long is a plain number too.
        private static BsonDocument Written(BsonDocument document, JsonOutputMode mode)
        {
            BsonValue Value(BsonValue value) => value switch
            {
                BsonDocument inner => new BsonDocument(inner.Select(element => new BsonElement(element.Name, Value(element.Value)))),
                BsonArray items => new BsonArray(items.Select(Value)),
                BsonDouble number when mode != JsonOutputMode.CanonicalExtendedJson && double.IsFinite(number.Value) => MongoNumbers.FromDouble(number.Value),
                BsonInt64 number when mode == JsonOutputMode.RelaxedExtendedJson => number.Value is >= int.MinValue and <= int.MaxValue ? new BsonInt32((int)number.Value)
                    : (Int128)(double)number.Value == number.Value ? new BsonDouble(number.Value) : number,
                _ => value
            };
            return (BsonDocument)Value(document);
        }

        private static BsonDocument Document(Random random, int depth)
        {
            var document = new BsonDocument();
            for (var fields = random.Next(6); fields > 0; fields--)
            {
                document[Text(random)] = Value(random, depth + 1);
            }
            return document;
        }

        private static BsonValue Value(Random random, int depth) => random.Next(depth > 4 ? 16 : 18) switch
        {
            0 => BsonNull.Value,
            1 => random.Next(2) == 0,
            2 => random.Next(int.MinValue, int.MaxValue),
            3 => random.NextInt64(long.MinValue, long.MaxValue),
            4 => (long)random.Next(100),
            5 => BitConverter.Int64BitsToDouble(random.NextInt64()) is var number && double.IsNaN(number) ? double.NaN : number,
            6 => (double)random.Next(-5, 5),
            7 => new[] { double.PositiveInfinity, double.NegativeInfinity, double.NaN, -0.0, double.Epsilon, double.MaxValue }[random.Next(6)],
            8 => Text(random),
            9 => new ObjectId([.. Bytes(random, 12)]),
            10 => new BsonDateTime(random.NextInt64(-70_000_000_000_000, 260_000_000_000_000)),
            11 => new BsonDecimal128(new Decimal128((decimal)random.NextDouble() * random.Next())),
            12 => new BsonBinaryData(Bytes(random, 16), new[] { BsonBinarySubType.Binary, BsonBinarySubType.UuidStandard, BsonBinarySubType.MD5, BsonBinarySubType.UserDefined }[random.Next(4)]),
            13 => new BsonTimestamp(random.NextInt64(0, long.MaxValue)),
            // Not one with "\/" in it: the driver's writer puts a second backslash there, which makes another pattern of it.
            14 => new BsonRegularExpression(new[] { "^a/b", "\\d+x", "[/]", "a\\\\", "ü" }[random.Next(5)], new[] { "", "i", "ims" }[random.Next(3)]),
            15 => random.Next(2) == 0 ? BsonMinKey.Value : BsonMaxKey.Value,
            16 => Document(random, depth),
            _ => new BsonArray(Enumerable.Range(0, random.Next(4)).Select(_ => Value(random, depth + 1)))
        };

        private static byte[] Bytes(Random random, int count)
        {
            var bytes = new byte[count];
            random.NextBytes(bytes);
            return bytes;
        }

        // Without a $ in front, which could be a key of Extended JSON.
        private static string Text(Random random)
        {
            string[] parts = ["a", "B", "_id", "0", " ", "'", "\"", "\\", "\n", "\r", "\t", "/", "//", "/*", "`", ";", "{", "]", ".", "é", "\u0001", char.ConvertFromUtf32(0x1F600), char.ConvertFromUtf32(0x2028)];
            return string.Concat(Enumerable.Range(0, random.Next(1, 5)).Select(_ => parts[random.Next(parts.Length)]));
        }
    }
}

using MongoDB.Bson;
using System.Text;
using static MDBNavigator.Providers.MongoDb.Tests.MongoScriptTesting;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // How the scripts of the tree write values and names. That the reader takes them back as they were: also MongoRoundTripTests.
    public class MongoLiteralsTests
    {
        // Names that a collection can have (tried on both servers) and that look like something else in a script.
        public static TheoryData<string> OddNames => new([
            "my-films", "2006films", "film list", " ", " films", "films ", "it's", "say \"hi\"", "C:\\films\\new", "\\", "\"", "\\\"", "a\nb", "a\r\nb", "a\tb", "`x`", "a;b",
            "a // b", "/* a", "x\").drop(); db.y.find(\"", "фильмы", "été", "映画", char.ConvertFromUtf32(0x1F600), "e" + (char)0x301,
            // Line ends that only JavaScript knows, a mark that turns the direction of the text, one without width, a blank that isn't one.
            "a" + (char)0x2028 + "b", "a" + (char)0x2029 + "b", "a" + (char)0x202E + "b", "a" + (char)0x200B + "b", "a" + (char)0xA0 + "b", "a" + (char)0xFEFF, "a" + (char)1 + "b",
            "\\u0041", "\\n",
            // A dot where no name can begin or end.
            "a.", "a..b", "a.2006", "a.b-c",
            // Methods in mongosh, there or here.
            "stats", "find", "version", "getCollection", "films.find", "stats.films", "constructor", "toString", "hasOwnProperty",
            "_films", "films._x", "__proto__", new string('x', 40) + "-" + new string('y', 80)
        ]);

        public static TheoryData<string> PlainNames => new([
            "films", "Films", "films_2006", "f", "class", "new", "null", "true", "db", "db.films", "system.profile", "fs.files", "a.b.c", "name", "length", "inspect", "Infinity"
        ]);

        [Theory]
        [MemberData(nameof(PlainNames))]
        public void A_plain_name_is_written_as_it_is(string name)
        {
            Assert.Equal($"db.{name}", MongoNames.Collection(name));
            Assert.Equal(name, Command<MongoFind>($"{MongoNames.Collection(name)}.find({{}})").Collection);
        }

        [Theory]
        [MemberData(nameof(OddNames))]
        public void Every_other_name_is_a_text_that_is_read_back(string name)
        {
            var written = MongoNames.Collection(name);

            Assert.StartsWith("db.getCollection(\"", written);
            Assert.Equal(name, Command<MongoFind>($"{written}.find({{}})").Collection);
            // Where it is an argument.
            Assert.Equal(name, Command<MongoRenameCollection>($"db.a.renameCollection({MongoLiterals.Text(name)})").NewName);
            // And as a field.
            Assert.Equal(name, Assert.Single(Value($"{{ {MongoLiterals.Key(name)}: 1 }}").AsBsonDocument).Name);
        }

        // Of a server that sends anything: the reader refuses half a character, but nothing breaks, and the text says which one it is.
        [Fact]
        public void Half_a_character_is_written_as_its_number() => Assert.Equal("\"a\\ud800b\"", MongoLiterals.Text("a" + (char)0xD800 + "b"));

        [Theory]
        [InlineData(0x0A, "\\n")]
        [InlineData(0x00, "\\u0000")]
        [InlineData(0x7F, "\\u007f")]
        [InlineData(0xA0, "\\u00a0")]
        [InlineData(0xAD, "\\u00ad")]
        [InlineData(0x200D, "\\u200d")]
        [InlineData(0x202E, "\\u202e")]
        [InlineData(0x2028, "\\u2028")]
        [InlineData(0xFEFF, "\\ufeff")]
        [InlineData(0xFFFD, "\\ufffd")]
        // A tag, which no editor shows.
        [InlineData(0xE0041, "\\udb40\\udc41")]
        public void What_nobody_sees_is_written_as_its_number(int character, string written)
        {
            var text = $"a{char.ConvertFromUtf32(character)}b";

            Assert.Equal($"\"a{written}b\"", MongoLiterals.Text(text));
            Assert.Equal(text, Value(MongoLiterals.Text(text)).AsString);
        }

        // Every method that the reader knows is one in mongosh too, so none of them is a plain name.
        [Fact]
        public void No_method_of_the_reader_is_a_plain_name()
            => Assert.All(MongoCommandReader.DatabaseMethods.Concat(MongoCommandReader.CollectionMethods), method => Assert.StartsWith("db.getCollection(", MongoNames.Collection(method)));

        public static TheoryData<BsonValue, string> Literals => new()
        {
            { 5, "5" }, { 5L, "NumberLong(\"5\")" }, { 5.5, "5.5" }, { 5.0, "Double(5)" }, { 1e300, "1E+300" }, { new BsonDouble(-0.0), "-0" }, { double.NaN, "NaN" }, { double.NegativeInfinity, "-Infinity" },
            { new BsonDecimal128(Decimal128.Parse("1.50")), "NumberDecimal(\"1.50\")" }, { true, "true" }, { BsonNull.Value, "null" }, { "it's", "\"it's\"" },
            { new BsonDateTime(1_136_073_600_000), "ISODate(\"2006-01-01T00:00:00Z\")" }, { new BsonDateTime(1_136_073_600_120), "ISODate(\"2006-01-01T00:00:00.120Z\")" },
            { new BsonDateTime(long.MaxValue), "new Date(9223372036854775807)" }, { ObjectId.Parse("0123456789abcdef01234567"), "ObjectId(\"0123456789abcdef01234567\")" },
            { new BsonBinaryData(new byte[] { 1, 2 }), "BinData(0, \"AQI=\")" }, { new BsonBinaryData(new Guid("00112233-4455-6677-8899-aabbccddeeff"), GuidRepresentation.Standard), "UUID(\"00112233-4455-6677-8899-aabbccddeeff\")" },
            { new BsonTimestamp(7, 8), "Timestamp(7, 8)" }, { BsonMinKey.Value, "MinKey()" }, { BsonMaxKey.Value, "MaxKey()" },
            { new BsonRegularExpression("^a\\d", "i"), "/^a\\d/i" }, { new BsonRegularExpression("a/b"), "RegExp(\"a/b\")" }, { new BsonRegularExpression("", "m"), "RegExp(\"\", \"m\")" },
            { new BsonRegularExpression("*"), "RegExp(\"*\")" }, { new BsonRegularExpression("a\nb"), "RegExp(\"a\\nb\")" }, { new BsonRegularExpression("a", "x"), "{ $regularExpression: { pattern: \"a\", options: \"x\" } }" },
            { new BsonDocument(), "{}" }, { new BsonArray(), "[]" }, { new BsonDocument { { "a.b", 1 }, { "$c", new BsonArray { 1, "x" } } }, "{ \"a.b\": 1, $c: [1, \"x\"] }" }
        };

        [Theory]
        [MemberData(nameof(Literals))]
        public void A_value_is_written_as_in_mongosh(BsonValue value, string text)
        {
            Assert.Equal(text, Written(value));
            Assert.True(new BsonDocument("v", value).ToBson().AsSpan().SequenceEqual(new BsonDocument("v", Value(text)).ToBson()));
        }

        // The reader refuses these; how they are written is what mongosh takes.
        [Fact]
        public void What_the_reader_refuses_is_written_all_the_same()
        {
            Assert.Equal("Code(\"return 1\")", Written(new BsonJavaScript("return 1")));
            Assert.Equal("undefined", Written(BsonUndefined.Value));
            ValueError($"{Here}Code(\"return 1\")");
        }

        [Fact]
        public void What_fits_in_a_line_stays_in_one()
        {
            var stage = new BsonDocument("$match", new BsonDocument { { "title", "ACADEMY DINOSAUR" }, { "year", new BsonDocument("$gt", 2000) } });
            var stages = new BsonArray { stage, new BsonDocument("$project", new BsonDocument { { "title", 1 }, { "actors", new BsonDocument("$map", new BsonDocument { { "input", "$actors" }, { "as", "actor" }, { "in", "$$actor.name" } }) } }) };

            Assert.Equal("{ $match: { title: \"ACADEMY DINOSAUR\", year: { $gt: 2000 } } }", Written(stage));
            Assert.Equal("""
                [
                  { $match: { title: "ACADEMY DINOSAUR", year: { $gt: 2000 } } },
                  {
                    $project: { title: 1, actors: { $map: { input: "$actors", as: "actor", in: "$$actor.name" } } }
                  }
                ]
                """.ReplaceLineEndings("\n"), Written(stages));
        }

        // A server keeps up to 200 levels, and a hostile one sends more. The reader refuses the text; the stack and the memory are what counts here.
        [Theory]
        [InlineData(80, true)]
        [InlineData(5_000, false)]
        public void Any_depth_is_written(int depth, bool isRead)
        {
            BsonValue value = new BsonDocument("text", new string('x', 200));
            for (var i = 0; i < depth; i++)
            {
                value = i % 2 == 0 ? new BsonArray { value } : new BsonDocument("a", value);
            }

            var text = Written(value);

            Assert.InRange(text.Length, depth, 100_000);
            Assert.Equal(isRead, MongoScript.Read($"db.films.insertOne({{ v: {text} }})").Failure is null);
        }

        [Fact]
        public void A_long_value_ends_soon_after_the_limit_of_a_script()
        {
            var value = new BsonArray(Enumerable.Range(0, 300_000).Select(i => new BsonDocument("number", i)));

            Assert.InRange(Written(value).Length, MongoScriptLimits.MaxScriptLength + 1, MongoScriptLimits.MaxScriptLength + 1_000);
        }

        private static string Written(BsonValue value)
        {
            var text = new StringBuilder();
            MongoLiterals.Write(value, text, indent: 0, used: 0);
            return text.ToString();
        }
    }
}

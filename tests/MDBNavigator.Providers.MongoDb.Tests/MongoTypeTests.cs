using MongoDB.Bson;
using static MDBNavigator.Providers.MongoDb.Tests.MongoScriptTesting;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // ObjectId("…") and the others, and Extended JSON.
    public class MongoTypeTests
    {
        private const string Uuid = "00112233-4455-6677-8899-aabbccddeeff";

        // The expected value as canonical Extended JSON, read by the driver.
        [Theory]
        [InlineData("ObjectId('64a1b2c3d4e5f60718293a4b')", "{ \"$oid\": \"64a1b2c3d4e5f60718293a4b\" }")]
        [InlineData("ObjectId(\"64A1B2C3D4E5F60718293A4B\")", "{ \"$oid\": \"64a1b2c3d4e5f60718293a4b\" }")]
        [InlineData("new ObjectId('64a1b2c3d4e5f60718293a4b')", "{ \"$oid\": \"64a1b2c3d4e5f60718293a4b\" }")]
        [InlineData("ObjectId('64a1b2c3d4e5f60718293a4b', )", "{ \"$oid\": \"64a1b2c3d4e5f60718293a4b\" }")]
        [InlineData("ISODate('2020-01-02')", "{ \"$date\": { \"$numberLong\": \"1577923200000\" } }")]
        [InlineData("ISODate('20200102')", "{ \"$date\": { \"$numberLong\": \"1577923200000\" } }")]
        [InlineData("ISODate('2020-01-02T10')", "{ \"$date\": { \"$numberLong\": \"1577959200000\" } }")]
        [InlineData("ISODate('2020-01-02 10:00')", "{ \"$date\": { \"$numberLong\": \"1577959200000\" } }")]
        [InlineData("ISODate('2020-01-02T10:00:00')", "{ \"$date\": { \"$numberLong\": \"1577959200000\" } }")]
        [InlineData("ISODate('20200102T100000Z')", "{ \"$date\": { \"$numberLong\": \"1577959200000\" } }")]
        [InlineData("ISODate('2020-01-02T10:00:00.5Z')", "{ \"$date\": { \"$numberLong\": \"1577959200500\" } }")]
        [InlineData("ISODate('2020-01-02T10:00:00.123456Z')", "{ \"$date\": { \"$numberLong\": \"1577959200123\" } }")]
        [InlineData("ISODate('2020-01-02T10:00:00+02:00')", "{ \"$date\": { \"$numberLong\": \"1577952000000\" } }")]
        [InlineData("ISODate('2020-01-02T10:00:00-0230')", "{ \"$date\": { \"$numberLong\": \"1577968200000\" } }")]
        [InlineData("ISODate('2020-01-02T10:00:00+02')", "{ \"$date\": { \"$numberLong\": \"1577952000000\" } }")]
        [InlineData("ISODate('1969-12-31T23:59:59.999Z')", "{ \"$date\": { \"$numberLong\": \"-1\" } }")]
        [InlineData("ISODate('0001-01-01T00:00:00+01:00')", "{ \"$date\": { \"$numberLong\": \"-62135600400000\" } }")]
        [InlineData("ISODate('9999-12-31T23:59:59.999-23:59')", "{ \"$date\": { \"$numberLong\": \"253402387139999\" } }")]
        [InlineData("new Date('2020-01-02')", "{ \"$date\": { \"$numberLong\": \"1577923200000\" } }")]
        // UTC here; the time zone of the computer in mongosh.
        [InlineData("new Date('2020-01-02T10:00:00')", "{ \"$date\": { \"$numberLong\": \"1577959200000\" } }")]
        [InlineData("new Date(5)", "{ \"$date\": { \"$numberLong\": \"5\" } }")]
        [InlineData("new Date(-1577923200000)", "{ \"$date\": { \"$numberLong\": \"-1577923200000\" } }")]
        [InlineData("NumberLong('5')", "{ \"$numberLong\": \"5\" }")]
        [InlineData("NumberLong(5)", "{ \"$numberLong\": \"5\" }")]
        [InlineData("NumberLong(-5)", "{ \"$numberLong\": \"-5\" }")]
        [InlineData("NumberLong('9223372036854775807')", "{ \"$numberLong\": \"9223372036854775807\" }")]
        // Exact, where mongosh loses the last digit.
        [InlineData("NumberLong(9007199254740993)", "{ \"$numberLong\": \"9007199254740993\" }")]
        [InlineData("Long('5')", "{ \"$numberLong\": \"5\" }")]
        [InlineData("NumberInt('5')", "{ \"$numberInt\": \"5\" }")]
        [InlineData("NumberInt(-2147483648)", "{ \"$numberInt\": \"-2147483648\" }")]
        [InlineData("Int32(5)", "{ \"$numberInt\": \"5\" }")]
        [InlineData("Double(1)", "{ \"$numberDouble\": \"1.0\" }")]
        [InlineData("Double('1.5')", "{ \"$numberDouble\": \"1.5\" }")]
        [InlineData("Double('-Infinity')", "{ \"$numberDouble\": \"-Infinity\" }")]
        [InlineData("Double(NaN)", "{ \"$numberDouble\": \"NaN\" }")]
        [InlineData("NumberDecimal('1.10')", "{ \"$numberDecimal\": \"1.10\" }")]
        [InlineData("NumberDecimal('1234567890123456789012345678901234')", "{ \"$numberDecimal\": \"1234567890123456789012345678901234\" }")]
        [InlineData("NumberDecimal('1e6000')", "{ \"$numberDecimal\": \"1E+6000\" }")]
        [InlineData("NumberDecimal('NaN')", "{ \"$numberDecimal\": \"NaN\" }")]
        [InlineData("NumberDecimal(1.1)", "{ \"$numberDecimal\": \"1.1\" }")]
        [InlineData("NumberDecimal(5)", "{ \"$numberDecimal\": \"5\" }")]
        [InlineData("Decimal128('1.10')", "{ \"$numberDecimal\": \"1.10\" }")]
        [InlineData("UUID('" + Uuid + "')", "{ \"$binary\": { \"base64\": \"ABEiM0RVZneImaq7zN3u/w==\", \"subType\": \"04\" } }")]
        [InlineData("UUID('00112233445566778899AABBCCDDEEFF')", "{ \"$binary\": { \"base64\": \"ABEiM0RVZneImaq7zN3u/w==\", \"subType\": \"04\" } }")]
        [InlineData("BinData(0, 'AQID')", "{ \"$binary\": { \"base64\": \"AQID\", \"subType\": \"00\" } }")]
        [InlineData("BinData(0, '')", "{ \"$binary\": { \"base64\": \"\", \"subType\": \"00\" } }")]
        [InlineData("new BinData(128, 'AQ==')", "{ \"$binary\": { \"base64\": \"AQ==\", \"subType\": \"80\" } }")]
        [InlineData("BinData(4, 'ABEiM0RVZneImaq7zN3u/w==')", "{ \"$binary\": { \"base64\": \"ABEiM0RVZneImaq7zN3u/w==\", \"subType\": \"04\" } }")]
        [InlineData("Timestamp(1, 2)", "{ \"$timestamp\": { \"t\": 1, \"i\": 2 } }")]
        [InlineData("Timestamp({ t: 1, i: 2 })", "{ \"$timestamp\": { \"t\": 1, \"i\": 2 } }")]
        [InlineData("Timestamp(4294967295, 4294967295)", "{ \"$timestamp\": { \"t\": 4294967295, \"i\": 4294967295 } }")]
        [InlineData("MinKey()", "{ \"$minKey\": 1 }")]
        [InlineData("MinKey", "{ \"$minKey\": 1 }")]
        [InlineData("new MaxKey()", "{ \"$maxKey\": 1 }")]
        [InlineData("MaxKey", "{ \"$maxKey\": 1 }")]
        // Extended JSON, relaxed and canonical.
        [InlineData("{ $oid: '64a1b2c3d4e5f60718293a4b' }", "{ \"$oid\": \"64a1b2c3d4e5f60718293a4b\" }")]
        [InlineData("{ $date: '2020-01-02T00:00:00Z' }", "{ \"$date\": { \"$numberLong\": \"1577923200000\" } }")]
        [InlineData("{ $date: { $numberLong: '1577923200000' } }", "{ \"$date\": { \"$numberLong\": \"1577923200000\" } }")]
        [InlineData("{ $numberInt: '5' }", "{ \"$numberInt\": \"5\" }")]
        [InlineData("{ $numberLong: '5' }", "{ \"$numberLong\": \"5\" }")]
        [InlineData("{ $numberDouble: '5' }", "{ \"$numberDouble\": \"5.0\" }")]
        [InlineData("{ $numberDouble: 'Infinity' }", "{ \"$numberDouble\": \"Infinity\" }")]
        [InlineData("{ $numberDecimal: '1.10' }", "{ \"$numberDecimal\": \"1.10\" }")]
        [InlineData("{ $uuid: '" + Uuid + "' }", "{ \"$binary\": { \"base64\": \"ABEiM0RVZneImaq7zN3u/w==\", \"subType\": \"04\" } }")]
        [InlineData("{ $binary: { base64: 'AQID', subType: '00' } }", "{ \"$binary\": { \"base64\": \"AQID\", \"subType\": \"00\" } }")]
        [InlineData("{ $binary: { subType: '80', base64: 'AQID' } }", "{ \"$binary\": { \"base64\": \"AQID\", \"subType\": \"80\" } }")]
        [InlineData("{ $timestamp: { t: 4294967295, i: 2 } }", "{ \"$timestamp\": { \"t\": 4294967295, \"i\": 2 } }")]
        [InlineData("{ $regularExpression: { pattern: 'a/b', options: 'ix' } }", "{ \"$regularExpression\": { \"pattern\": \"a/b\", \"options\": \"ix\" } }")]
        [InlineData("{ $minKey: 1 }", "{ \"$minKey\": 1 }")]
        [InlineData("{ $maxKey: 1 }", "{ \"$maxKey\": 1 }")]
        public void Every_type_has_its_forms(string literal, string expected)
        {
            var value = Value(literal);
            var wanted = BsonDocument.Parse($"{{ \"v\" : {expected} }}")["v"];

            Assert.Equal(wanted.BsonType, value.BsonType);
            Assert.Equal(wanted, value);
        }

        [Fact]
        public void An_operator_with_a_similar_name_stays_an_operator()
            => Assert.Equal(new BsonDocument { { "$regex", "^a" }, { "$options", "i" } }, Value("{ $regex: '^a', $options: 'i' }"));

        [Fact]
        public void New_ones_are_made_and_now_is_now()
        {
            Assert.NotEqual(Value("ObjectId()").AsObjectId, Value("ObjectId()").AsObjectId);
            Assert.NotEqual(Value("UUID()"), Value("UUID()"));
            Assert.Equal(BsonBinarySubType.UuidStandard, Value("UUID()").AsBsonBinaryData.SubType);
            foreach (var now in new[] { "ISODate()", "new Date()", "new Date", "new ISODate()" })
            {
                Assert.InRange(Value(now).ToUniversalTime(), DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));
            }
        }

        [Theory]
        [InlineData("ObjectId(¦'64a1')", "ObjectId")]
        [InlineData("ObjectId(¦'64a1b2c3d4e5f60718293a4g')", "ObjectId")]
        [InlineData("ObjectId(¦5)", "ObjectId")]
        [InlineData("ObjectId(¦null)", "ObjectId")]
        [InlineData("NumberLong(¦'abc')", "NumberLong")]
        [InlineData("NumberLong(¦'1.5')", "NumberLong")]
        [InlineData("NumberLong(¦1.5)", "NumberLong")]
        [InlineData("NumberLong(¦'9223372036854775808')", "NumberLong")]
        [InlineData("NumberLong(¦1e300)", "NumberLong")]
        [InlineData("NumberLong(¦true)", "NumberLong")]
        [InlineData("Long(¦'')", "Long")]
        [InlineData("NumberInt(¦2147483648)", "NumberInt")]
        [InlineData("NumberInt(¦5.7)", "NumberInt")]
        [InlineData("Int32(¦'x')", "Int32")]
        [InlineData("NumberDecimal(¦'abc')", "NumberDecimal")]
        [InlineData("NumberDecimal(¦'1e7000')", "NumberDecimal")]
        [InlineData("NumberDecimal(¦'12345678901234567890123456789012345678901')", "NumberDecimal")]
        [InlineData("Decimal128(¦[1])", "Decimal128")]
        [InlineData("Double(¦'1,5')", "Double")]
        [InlineData("Double(¦'1e999')", "Double")]
        [InlineData("UUID(¦'x')", "UUID")]
        [InlineData("UUID(¦5)", "UUID")]
        [InlineData("BinData(¦256, 'AQID')", "BinData")]
        [InlineData("BinData(¦-1, 'AQID')", "BinData")]
        [InlineData("BinData(¦0, '***')", "BinData")]
        [InlineData("BinData(¦0, 'AQI')", "BinData")]
        [InlineData("BinData(¦0, 'AQ ID')", "BinData")]
        // A UUID has 16 bytes.
        [InlineData("BinData(¦4, 'AQID')", "BinData")]
        [InlineData("BinData(¦3, 'AQID')", "BinData")]
        [InlineData("Timestamp(¦4294967296, 0)", "Timestamp")]
        [InlineData("Timestamp(¦-1, 0)", "Timestamp")]
        [InlineData("Timestamp(¦1, 1.5)", "Timestamp")]
        [InlineData("Timestamp(¦1)", "Timestamp")]
        [InlineData("Timestamp(¦{ t: 1 })", "Timestamp")]
        [InlineData("RegExp(¦/a/)", "RegExp")]
        [InlineData("new Date(¦1.5)", "Date")]
        [InlineData("new Date(¦true)", "Date")]
        [InlineData("ISODate(¦5)", "ISODate")]
        public void A_value_that_isn_t_what_it_says_is_refused(string literal, string type)
            => Assert.StartsWith($"This isn't a value for {type}, which is written ", ValueError(literal).Message);

        [Theory]
        [InlineData("ISODate(¦'2020')")]
        [InlineData("ISODate(¦'2020-01')")]
        [InlineData("ISODate(¦'2020-02-30')")]
        [InlineData("ISODate(¦'2020-13-01')")]
        [InlineData("ISODate(¦'0000-01-01')")]
        [InlineData("ISODate(¦'2020-01-02T24:00:00Z')")]
        [InlineData("ISODate(¦'2020-01-02T10:60')")]
        [InlineData("ISODate(¦'2020-01-02T10:00:60')")]
        [InlineData("ISODate(¦'2020-01-02T10:00:00+24:00')")]
        [InlineData("ISODate(¦'2020-01-02Z')")]
        [InlineData("ISODate(¦' 2020-01-02')")]
        [InlineData("ISODate(¦'2020-01-02\\n')")]
        [InlineData("ISODate(¦'')")]
        [InlineData("new Date(¦'Jan 2 2020')")]
        public void A_text_that_isn_t_a_date_is_refused(string literal) => Assert.Equal(MongoDates.BadDate, ValueError(literal).Message);

        [Theory]
        [InlineData("¦Date('2020-01-02')", MongoConstructors.DateWithoutNew)]
        [InlineData("¦Date()", MongoConstructors.DateWithoutNew)]
        [InlineData("new Date(2020, ¦0, 2)", MongoConstructors.LocalDate)]
        [InlineData("¦NumberLong()", "NumberLong is written NumberLong(\"5\").")]
        [InlineData("NumberLong('5', ¦5)", "NumberLong is written NumberLong(\"5\").")]
        [InlineData("¦BinData(0)", "BinData is written BinData(0, \"AQID\").")]
        [InlineData("¦Timestamp()", "Timestamp is written Timestamp(1767225600, 1).")]
        [InlineData("MinKey(¦1)", "MinKey is written MinKey().")]
        [InlineData("¦ObjectId", "ObjectId needs brackets, as in ObjectId(\"64a1b2c3d4e5f60718293a4b\").")]
        [InlineData("¦Date", "Date needs brackets, as in new Date(\"2026-01-31\").")]
        [InlineData("¦ObjectID('64a1b2c3d4e5f60718293a4b')", "There is no \"ObjectID\" for a value. Did you mean ObjectId?")]
        [InlineData("¦NumberLnog(5)", "There is no \"NumberLnog\" for a value. Did you mean NumberLong?")]
        // Before what is wrong in its brackets.
        [InlineData("¦Foo(function () {})", "There is no \"Foo\" for a value.")]
        [InlineData("new ¦Map([1])", "There is no \"Map\" for a value.")]
        [InlineData("¦new 5", "The name \"new\" stands for nothing here. A text needs quotes around it.")]
        [InlineData("¦Long.fromString('5')", MongoTokens.Calculation)]
        public void A_call_that_makes_no_value_is_refused(string literal, string message) => Assert.Equal(message, ValueError(literal).Message);

        [Theory]
        [InlineData("{ ¦$oid: 5 }", "$oid")]
        [InlineData("{ ¦$oid: 'x' }", "$oid")]
        [InlineData("{ ¦$oid: '64a1b2c3d4e5f60718293a4b', a: 1 }", "$oid")]
        [InlineData("{ a: 1, ¦$oid: '64a1b2c3d4e5f60718293a4b' }", "$oid")]
        [InlineData("{ ¦$oid: '64a1b2c3d4e5f60718293a4b', $date: 1 }", "$oid")]
        [InlineData("{ ¦$date: 'yesterday' }", "$date")]
        [InlineData("{ ¦$date: 5 }", "$date")]
        [InlineData("{ ¦$numberInt: 5 }", "$numberInt")]
        [InlineData("{ ¦$numberInt: '2147483648' }", "$numberInt")]
        [InlineData("{ ¦$numberLong: '5.5' }", "$numberLong")]
        [InlineData("{ ¦$numberDouble: 'x' }", "$numberDouble")]
        [InlineData("{ ¦$numberDecimal: 1 }", "$numberDecimal")]
        [InlineData("{ ¦$uuid: 'x' }", "$uuid")]
        [InlineData("{ ¦$binary: 'AQID' }", "$binary")]
        [InlineData("{ ¦$binary: { base64: 'AQID' } }", "$binary")]
        [InlineData("{ ¦$binary: { base64: 'AQID', subType: 0 } }", "$binary")]
        [InlineData("{ ¦$binary: { base64: 'AQID', subType: '100' } }", "$binary")]
        [InlineData("{ ¦$binary: { base64: 'AQID', subType: '04' } }", "$binary")]
        [InlineData("{ ¦$timestamp: { t: 1, i: 2, x: 3 } }", "$timestamp")]
        [InlineData("{ ¦$timestamp: { t: -1, i: 2 } }", "$timestamp")]
        [InlineData("{ ¦$regularExpression: { pattern: 'a', options: 'g' } }", "$regularExpression")]
        [InlineData("{ ¦$regularExpression: { pattern: 'a\\0', options: '' } }", "$regularExpression")]
        [InlineData("{ ¦$minKey: true }", "$minKey")]
        [InlineData("{ ¦$maxKey: 2 }", "$maxKey")]
        [InlineData("{ ¦$undefined: true }", "$undefined")]
        [InlineData("{ ¦$symbol: 'a' }", "$symbol")]
        [InlineData("{ ¦$dbPointer: { } }", "$dbPointer")]
        public void Extended_JSON_that_isn_t_right_is_refused(string literal, string key) => Assert.StartsWith($"{key} ", ValueError(literal).Message);
    }
}

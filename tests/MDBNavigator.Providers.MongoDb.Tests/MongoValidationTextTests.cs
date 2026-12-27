using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // "errInfo" as MongoDB 8.0.40 sent it, for a $jsonSchema and for a validator that is a filter.
    public class MongoValidationTextTests
    {
        private static string? Read(string details)
            => MongoValidationText.Read(BsonDocument.Parse($"{{ index: 0, code: 121, errmsg: 'Document failed validation', errInfo: {{ failingDocumentId: 1, details: {details} }} }}"));

        [Fact]
        public void Each_broken_rule_of_a_schema_is_a_line_with_its_field()
            => Assert.Equal("""
                name: must be a text of 2 letters: type did not match (rule: {"bsonType": "string"}, value: 5)
                year: comparison failed (rule: {"minimum": 1900}, value: 1800)
                not allowed: extra, more
                missing: title
                """.ReplaceLineEndings("\n"), Read("""
                {
                  operatorName: '$jsonSchema',
                  schemaRulesNotSatisfied: [
                    { operatorName: 'properties', propertiesNotSatisfied: [
                      { propertyName: 'name', description: 'must be a text of 2 letters', details: [
                        { operatorName: 'bsonType', specifiedAs: { bsonType: 'string' }, reason: 'type did not match', consideredValue: 5, consideredType: 'int' }] },
                      { propertyName: 'year', details: [{ operatorName: 'minimum', specifiedAs: { minimum: 1900 }, reason: 'comparison failed', consideredValue: 1800 }] }] },
                    { operatorName: 'additionalProperties', specifiedAs: { additionalProperties: false }, additionalProperties: ['extra', 'more'] },
                    { operatorName: 'required', specifiedAs: { required: ['title'] }, missingProperties: ['title'] }]
                }
                """));

        [Fact]
        public void A_field_inside_a_field_and_an_item_have_their_whole_path()
            => Assert.Equal("""
                tags[1]: type did not match (rule: {"bsonType": "string"}, value: 5)
                address: missing: city
                address.zip: type did not match (rule: {"bsonType": "string"}, value: 1)
                """.ReplaceLineEndings("\n"), Read("""
                {
                  operatorName: '$jsonSchema',
                  schemaRulesNotSatisfied: [
                    { operatorName: 'properties', propertiesNotSatisfied: [
                      { propertyName: 'tags', details: [{ operatorName: 'items', reason: 'At least one item did not match the sub-schema', itemIndex: 1, details: [
                        { operatorName: 'bsonType', specifiedAs: { bsonType: 'string' }, reason: 'type did not match', consideredValue: 5, consideredType: 'int' }] }] },
                      { propertyName: 'address', details: [
                        { operatorName: 'required', specifiedAs: { required: ['city'] }, missingProperties: ['city'] },
                        { operatorName: 'properties', propertiesNotSatisfied: [{ propertyName: 'zip', details: [
                          { operatorName: 'bsonType', specifiedAs: { bsonType: 'string' }, reason: 'type did not match', consideredValue: 1, consideredType: 'int' }] }] }] }] }]
                }
                """));

        // A hostile server's words: nothing else keeps them short.
        [Theory]
        [InlineData("reason", "")]
        [InlineData("operatorName", "breaks the rule ")]
        public void The_servers_own_words_are_kept_short(string name, string before)
        {
            var text = Read($"{{ {name}: '{new string('x', 100_000)}' }}")!;

            Assert.StartsWith(before + "xxx", text);
            Assert.InRange(text.Length, 100, 300);
        }

        [Theory]
        [InlineData("{ operatorName: '$and', clausesNotSatisfied: [{ index: 0, details: { operatorName: '$gte', specifiedAs: { year: { $gte: 1900 } }, reason: 'comparison failed', consideredValue: 3 } }, "
            + "{ index: 1, details: { operatorName: '$type', specifiedAs: { name: { $type: 'string' } }, reason: 'field was missing' } }] }",
            "comparison failed (rule: {\"year\": {\"$gte\": 1900}}, value: 3)\nfield was missing (rule: {\"name\": {\"$type\": \"string\"}})")]
        [InlineData("{ operatorName: '$expr', specifiedAs: { $expr: { $gt: ['$a', '$b'] } }, reason: 'expression did not match', expressionResult: false }",
            "expression did not match (rule: {\"$expr\": {\"$gt\": [\"$a\", \"$b\"]}})")]
        // Something this doesn't know still says which rule it was.
        [InlineData("{ operatorName: '$nor', clausesSatisfied: [{ index: 0 }] }", "breaks the rule $nor")]
        [InlineData("{}", "breaks the rule of the collection")]
        public void A_validator_that_is_a_filter_says_its_rule(string details, string expected) => Assert.Equal(expected, Read(details));

        [Theory]
        [InlineData("{ code: 121 }")]
        [InlineData("{ errInfo: 5 }")]
        [InlineData("{ errInfo: { details: 'x' } }")]
        public void Without_reasons_there_are_none(string answer) => Assert.Null(MongoValidationText.Read(BsonDocument.Parse(answer)));

        // The driver writes 100 levels at most, and MongoDB keeps more.
        [Theory]
        [InlineData(50)]
        [InlineData(100)]
        [InlineData(180)]
        [InlineData(250)]
        public void A_value_of_any_depth_can_be_shown(int levels)
            => Assert.StartsWith("too deep (value: {\"a\": {\"a\": ", MongoValidationText.Read(new BsonDocument("errInfo", new BsonDocument("details", TooDeep(levels)))));

        // It is only the more of an error, and the error itself has to reach the user.
        [Fact]
        public void What_can_not_be_read_is_left_out() => Assert.Null(MongoValidationText.Read(new BsonDocument("errInfo", new BsonDocument("details", TooDeep(251)))));

        internal static BsonDocument TooDeep(int levels)
        {
            BsonValue value = 1;
            for (var i = 0; i < levels; i++)
            {
                value = new BsonDocument("a", value);
            }
            return new BsonDocument { { "operatorName", "$jsonSchema" }, { "reason", "too deep" }, { "consideredValue", value } };
        }

        [Fact]
        public void Many_lines_long_values_and_deep_schemas_are_cut()
        {
            var rule = new BsonDocument { { "operatorName", "maxLength" }, { "reason", "too long" }, { "consideredValue", new string('x', 1_000_000) } };
            var many = new BsonDocument("propertiesNotSatisfied", new BsonArray(Enumerable.Range(0, 100_000).Select(i => new BsonDocument { { "propertyName", $"f{i}\nx" }, { "details", new BsonArray { rule } } })));
            var lines = MongoValidationText.Read(new BsonDocument("errInfo", new BsonDocument("details", many)))!.Split('\n');

            Assert.Equal(MongoValidationText.MaxLines + 1, lines.Length);
            Assert.StartsWith("f0 x: too long (value: \"xxx", lines[0]);
            Assert.All(lines, line => Assert.InRange(line.Length, 1, 300));
            Assert.Equal(MongoValidationText.More, lines[^1]);

            var deep = rule;
            for (var i = 0; i < 1000; i++)
            {
                deep = new BsonDocument("details", deep);
            }
            Assert.Equal("breaks the rule of the collection", MongoValidationText.Read(new BsonDocument("errInfo", new BsonDocument("details", deep))));
        }
    }
}

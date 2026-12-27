using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // A collection's fields, from the answers to MongoFields.Projection.
    public class MongoFieldsTests
    {
        // "title:string year:int" is one document of the sample.
        private static BsonDocument Document(string fields) => new("f", new BsonArray(fields.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(field => field.Split(':')).Select(parts => new BsonDocument { { "k", parts[0] }, { "t", parts[1] } })));

        private static string[] Fields(params string[] documents)
            => MongoFields.From(documents.Select(Document).ToList()).Select(field => $"{field.ColumnName}:{field.DataType}:{field.SampleCount}").ToArray();

        [Fact]
        public void The_id_comes_first_then_the_fields_as_they_appear()
            => Assert.Equal(["_id:objectId:2", "b:string:1", "a:int:2", "c:date:1"], Fields("b:string _id:objectId a:int", "_id:objectId a:int c:date"));

        [Fact]
        public void A_field_with_several_types_is_mixed()
            => Assert.Equal(["a:mixed:3"], Fields("a:int", "a:string", "a:int"));

        [Fact]
        public void Null_counts_only_when_there_is_nothing_else()
            => Assert.Equal(["a:int:3", "b:null:1", "c:mixed:3"], Fields("a:null b:null c:int", "a:int c:string", "a:null c:null"));

        [Fact]
        public void An_object_is_called_a_document()
            => Assert.Equal(["a:document:1", "b:array:1"], Fields("a:object b:array"));

        // Every type that BSON has, by the names of $type.
        [Theory]
        [InlineData("double")]
        [InlineData("string")]
        [InlineData("array")]
        [InlineData("binData")]
        [InlineData("undefined")]
        [InlineData("objectId")]
        [InlineData("bool")]
        [InlineData("date")]
        [InlineData("null")]
        [InlineData("regex")]
        [InlineData("dbPointer")]
        [InlineData("javascript")]
        [InlineData("symbol")]
        [InlineData("javascriptWithScope")]
        [InlineData("int")]
        [InlineData("timestamp")]
        [InlineData("long")]
        [InlineData("decimal")]
        [InlineData("minKey")]
        [InlineData("maxKey")]
        public void The_type_is_called_as_the_server_calls_it(string type) => Assert.Equal([$"a:{type}:1"], Fields($"a:{type}"));

        [Fact]
        public void What_is_no_type_is_unknown()
            => Assert.Equal(["a:unknown:1", "b:unknown:1", "c:mixed:2"], Fields("a:text b:String c:text", "c:int"));

        [Fact]
        public void Every_field_is_nullable_and_none_has_a_length()
            => Assert.All(MongoFields.From([Document("_id:objectId a:string")]), field => Assert.True(field is { IsNullable: true, MaxLength: null }));

        [Fact]
        public void No_documents_have_no_fields() => Assert.Empty(MongoFields.From([]));

        [Fact]
        public void A_collection_with_values_as_field_names_is_cut()
        {
            var document = Document(string.Join(' ', Enumerable.Range(0, MongoFields.MaxFields + 5).Select(i => $"f{i}:int")));

            Assert.Equal(MongoFields.MaxFields, MongoFields.From([document]).Count);
        }
    }
}

using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Bson.IO;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    public class MongoColumnsTests
    {
        private readonly MongoColumns _columns = new();

        [Fact]
        public void A_result_without_documents_has_an_empty_list_once()
        {
            Assert.Equal("", _columns.Changes());
            Assert.Null(_columns.Changes());
        }

        [Fact]
        public void The_columns_are_the_fields_in_the_order_they_first_appear()
        {
            var row = _columns.Row(new BsonDocument { { "_id", 1 }, { "title", "Alien" }, { "studio", new BsonDocument("name", "Fox") } });

            Assert.Equal([1, "Alien", """{"name": "Fox"}"""], row);
            Assert.Equal("_id: int (Number), title: string (Text), studio: document (Json)", _columns.Changes());
        }

        [Fact]
        public void A_new_field_makes_the_list_come_again_and_the_earlier_rows_stay_shorter()
        {
            Assert.Equal([1], _columns.Row(new BsonDocument("_id", 1)));
            Assert.Equal("_id: int (Number)", _columns.Changes());
            Assert.Equal([2], _columns.Row(new BsonDocument("_id", 2)));
            Assert.Null(_columns.Changes());

            Assert.Equal([3, true], _columns.Row(new BsonDocument { { "seen", true }, { "_id", 3 } }));
            Assert.Equal("_id: int (Number), seen: bool (Boolean)", _columns.Changes());
        }

        [Fact]
        public void A_field_that_is_not_there_is_null_and_a_row_has_all_the_columns_so_far()
        {
            _columns.Row(new BsonDocument { { "a", 1 }, { "b", 2 }, { "c", 3 } });

            Assert.Equal([null, 2, null], _columns.Row(new BsonDocument("b", 2)));
            Assert.Equal([null, null, null], _columns.Row([]));
        }

        [Theory]
        // Null says nothing about a column; alone it is all there is to say.
        [InlineData("{ v: [null, null] }", "v: null (Other)")]
        [InlineData("{ v: [null, 1, null] }", "v: int (Number)")]
        [InlineData("{ v: ['a', 'b'] }", "v: string (Text)")]
        [InlineData("{ v: [1, 2.5] }", "v: mixed (Number)")]
        [InlineData("{ v: [{}, []] }", "v: mixed (Json)")]
        [InlineData("{ v: [1, 'a'] }", "v: mixed (Other)")]
        [InlineData("{ v: [1, 'a', 1] }", "v: mixed (Other)")]
        public void The_type_of_a_column_is_what_all_its_values_so_far_have_in_common(string values, string expected)
        {
            foreach (var value in BsonDocument.Parse(values)["v"].AsBsonArray)
            {
                _columns.Row(new BsonDocument("v", value));
            }

            Assert.Equal(expected, _columns.Changes());
        }

        [Fact]
        public void A_type_that_becomes_known_or_mixed_makes_the_list_come_again()
        {
            _columns.Row(new BsonDocument("v", BsonNull.Value));
            Assert.Equal("v: null (Other)", _columns.Changes());
            _columns.Row(new BsonDocument("v", 1));
            Assert.Equal("v: int (Number)", _columns.Changes());
            _columns.Row(new BsonDocument("v", 1.5));
            Assert.Equal("v: mixed (Number)", _columns.Changes());
            _columns.Row(new BsonDocument("v", 2));
            Assert.Null(_columns.Changes());
            _columns.Row(new BsonDocument("v", "a"));
            Assert.Equal("v: mixed (Other)", _columns.Changes());
            _columns.Row(new BsonDocument("v", 3));
            Assert.Null(_columns.Changes());
        }

        [Fact]
        public void The_fields_after_the_thousandth_are_one_document()
        {
            _columns.Row(new BsonDocument(Enumerable.Range(0, 999).Select(i => new BsonElement($"f{i}", i))));

            var row = _columns.Row(new BsonDocument { { "x", 1 }, { "y", new BsonDateTime(0) }, { "z", 3 } });

            Assert.Equal(1_001, row.Length);
            Assert.Equal(1, row[999]);
            Assert.Equal("""{"y": {"$date": "1970-01-01T00:00:00Z"}, "z": 3}""", row[1_000]);
            var last = _columns.TakeChanged()![^1];
            Assert.Equal(("(more fields)", DbTypeCategory.Json, "document"), (last.Name, last.Category, last.DataTypeName));
        }

        // Also that nothing is made of them first: there can be 16 MB in one document.
        [Fact]
        public void Those_fields_are_cut_when_the_row_has_no_room_for_them()
        {
            _columns.Row(new BsonDocument(Enumerable.Range(0, 1_000).Select(i => new BsonElement($"f{i}", i))));
            var text = new string((char)1, 1024 * 1024);
            var document = new ByteArrayBuffer(new BsonDocument { { "x", text }, { "y", text }, { "z", text } }.ToBson(), isReadOnly: true);

            var before = GC.GetAllocatedBytesForCurrentThread();
            var row = _columns.Read(document, maxRowBytes: 5_000).Row;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal("[too large to show: 3.0 MB]", row[1_000]);
            Assert.True(allocated < 1024 * 1024, $"{allocated:N0}");
        }

        [Fact]
        public void A_field_that_has_the_name_of_that_column_is_a_column_of_its_own()
        {
            var row = _columns.Row(new BsonDocument { { "(more fields)", 1 }, { new string('n', 1_001), 2 } });

            Assert.Equal([1, $$"""{"{{new string('n', 1_001)}}": 2}"""], row);
        }

        [Fact]
        public void The_row_limit_counts_all_values_and_cuts_the_large_ones_that_do_not_fit()
        {
            var text = new string('a', 2_000);

            var row = _columns.Row(new BsonDocument { { "a", text }, { "b", text }, { "c", 5 }, { "d", "short" } }, maxRowBytes: 3_000);

            Assert.Equal([text, new string('a', 1_000) + "… [cut: 2 KB in total]", 5, "short"], row);
        }

        [Fact]
        public void A_field_that_is_there_twice_counts_with_its_last_value()
        {
            var document = new BsonDocument(allowDuplicateNames: true) { { "a", 1 }, { "b", 2 }, { "a", 3 } };

            Assert.Equal([3, 2], _columns.Row(document));
        }

        [Fact]
        public void The_values_of_a_list_are_rows_of_one_column()
        {
            var list = new BsonDocument { { "0", "Fox" }, { "1", BsonNull.Value }, { "2", 5 }, { "3", new BsonDocument("a", 1) } }.ToBson();

            var rows = _columns.ReadValues("studio.name", new ByteArrayBuffer(list, isReadOnly: true), long.MaxValue).Select(row => Assert.Single(row().Row));

            Assert.Equal(["Fox", null, 5, """{"a": 1}"""], rows);
            Assert.Equal("studio.name: mixed (Other)", _columns.Changes());
        }

        [Fact]
        public void An_answer_is_shown_without_what_every_answer_has()
        {
            var answer = new BsonDocument { { "db", "smoke" }, { "ok", 1.0 }, { "$clusterTime", new BsonDocument() }, { "operationTime", new BsonTimestamp(5) } };

            Assert.Equal(["smoke"], _columns.Read(new ByteArrayBuffer(answer.ToBson(), isReadOnly: true), long.MaxValue, isAnswer: true).Row);
            Assert.Equal("db: string (Text)", _columns.Changes());
        }

        // The server keeps a text whose bytes aren't UTF-8, and the driver's own reading throws for it.
        [Fact]
        public void Bytes_that_are_no_UTF8_are_shown_as_such()
        {
            var bytes = new BsonDocument("v", "a?b").ToBson();
            bytes[Array.IndexOf(bytes, (byte)'?')] = 0xFF;

            var row = _columns.Read(new ByteArrayBuffer(bytes, isReadOnly: true), long.MaxValue).Row;

            Assert.Equal(["a" + (char)0xFFFD + "b"], row);
        }

        [Fact]
        public void Bytes_that_are_no_document_throw_what_the_runner_turns_into_an_error()
        {
            var bytes = new BsonDocument("v", 1).ToBson();
            // DBPointer, which the driver doesn't know.
            bytes[4] = 0x0C;

            Assert.Throws<FormatException>(() => _columns.Read(new ByteArrayBuffer(bytes, isReadOnly: true), long.MaxValue));
        }
    }
}

using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using System.Text;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What the tests of the result cells share: values as they come from a server, in bytes.
    internal static class MongoCellTesting
    {
        // Runs read with a reader that stands right before the value, and checks that it stands right after it at the end.
        internal static T Read<T>(BsonValue value, Func<BsonBinaryReader, BsonType, T> read)
        {
            var bytes = new BsonDocument { { "v", value }, { "after", 7 } }.ToBson();
            using var reader = new BsonBinaryReader(new MemoryStream(bytes));
            reader.ReadStartDocument();
            var type = reader.ReadBsonType();
            Assert.Equal("v", reader.ReadName());
            var result = read(reader, type);
            Assert.Equal(BsonType.Int32, reader.ReadBsonType());
            Assert.Equal("after", reader.ReadName());
            Assert.Equal(7, reader.ReadInt32());
            return result;
        }

        internal static MongoCell Cell(BsonValue value, long bytesLeft = long.MaxValue) => Read(value, (reader, type) => MongoCellValue.Read(reader, type, bytesLeft));

        internal static string Json(BsonValue value) => Read(value, (reader, type) =>
        {
            var json = new StringBuilder();
            MongoJson.Write(reader, type, json);
            return json.ToString();
        });

        internal static object?[] Row(this MongoColumns columns, BsonDocument document, long maxRowBytes = long.MaxValue)
            => columns.Read(new ByteArrayBuffer(document.ToBson(), isReadOnly: true), maxRowBytes).Row;

        // "name: type (category)" of each column, or null when nothing changed.
        internal static string? Changes(this MongoColumns columns)
            => columns.TakeChanged() is { } list ? string.Join(", ", list.Select(column => $"{column.Name}: {column.DataTypeName} ({column.Category})")) : null;
    }
}

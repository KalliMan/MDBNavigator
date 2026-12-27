using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.MongoDb
{
    // A cell, and what its column learns from it. Category: null for a value that says nothing about its column (null).
    // Bytes: what it took from the row's limit.
    internal readonly record struct MongoCell(object? Value, BsonType Type, DbTypeCategory? Category, long Bytes);

    // Result cells are sent to the browser as JSON. Read straight from the document's bytes.
    // Numbers are numbers where JavaScript holds them, and text otherwise; dates are UTC, always with three digits for the milliseconds,
    // so that the grid can sort them as text; a nested document or list is JSON text (MongoJson), as PostgreSQL's json is. A type that JSON
    // and people have no form for is written as the literal that the reader of commands takes, such as Timestamp(5, 1).
    // Keep in sync with the UI type CellValue (mdb-navigator-ui/src/models/databaseCommand/result/cellValue.ts):
    // every shape produced here must be one of its cases.
    internal static class MongoCellValue
    {
        // Above this a JavaScript number skips integers (Number.MAX_SAFE_INTEGER).
        private const long MaxSafeInteger = 9_007_199_254_740_991;

        // Values of this size or less are always read whole: numbers, short text. Only big values are cut.
        internal const int SmallValueBytes = 1024;

        // What a value of a fixed size counts.
        private const int FixedBytes = 8;

        private const string DateFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

        private static readonly long FirstDate = new DateTimeOffset(DateTime.MinValue, TimeSpan.Zero).ToUnixTimeMilliseconds();
        private static readonly long LastDate = new DateTimeOffset(DateTime.MaxValue, TimeSpan.Zero).ToUnixTimeMilliseconds();

        // reader: right before the value, which is of this type. bytesLeft: what the row may still take; a value of more than
        // SmallValueBytes that doesn't fit is cut (CutCellText).
        internal static MongoCell Read(BsonBinaryReader reader, BsonType type, long bytesLeft)
        {
            switch (type)
            {
                case BsonType.Null:
                    reader.ReadNull();
                    return new(null, type, null, 0);
                case BsonType.Undefined:
                    reader.ReadUndefined();
                    return new(null, type, null, 0);
                case BsonType.Int32:
                    return Fixed(reader.ReadInt32(), DbTypeCategory.Number);
                case BsonType.Int64:
                    return Fixed(Integer(reader.ReadInt64()), DbTypeCategory.Number);
                case BsonType.Double:
                    return Fixed(Real(reader.ReadDouble()), DbTypeCategory.Number);
                case BsonType.Decimal128:
                    return Fixed(reader.ReadDecimal128().ToString(), DbTypeCategory.Number);
                case BsonType.Boolean:
                    return Fixed(reader.ReadBoolean(), DbTypeCategory.Boolean);
                case BsonType.DateTime:
                    return Fixed(Date(reader.ReadDateTime()), DbTypeCategory.DateTime);
                case BsonType.ObjectId:
                    return Fixed(reader.ReadObjectId().ToString(), DbTypeCategory.Other);
                case BsonType.Timestamp:
                    var timestamp = new BsonTimestamp(reader.ReadTimestamp());
                    return Fixed(string.Create(CultureInfo.InvariantCulture, $"Timestamp({(uint)timestamp.Timestamp}, {(uint)timestamp.Increment})"), DbTypeCategory.Other);
                case BsonType.MinKey:
                    reader.ReadMinKey();
                    return Fixed("MinKey()", DbTypeCategory.Other);
                case BsonType.MaxKey:
                    reader.ReadMaxKey();
                    return Fixed("MaxKey()", DbTypeCategory.Other);
                case BsonType.String:
                    return Text(reader.ReadString(), DbTypeCategory.Text);
                case BsonType.Symbol:
                    return Text(reader.ReadSymbol(), DbTypeCategory.Text);
                case BsonType.JavaScript:
                    return Text(reader.ReadJavaScript(), DbTypeCategory.Text);
                case BsonType.RegularExpression:
                    return Text(reader.ReadRegularExpression().ToString(), DbTypeCategory.Other);
                case BsonType.Binary:
                    var binary = reader.ReadBinaryData();
                    return UuidOf(binary) is { } uuid ? Fixed(uuid, DbTypeCategory.Other)
                        : Fits(binary.Bytes.Length) ? new("0x" + Convert.ToHexString(binary.Bytes), type, DbTypeCategory.Binary, binary.Bytes.Length)
                        : Cut(null, binary.Bytes.Length, DbTypeCategory.Binary);
                case BsonType.Document or BsonType.Array:
                    // Its size is its first number.
                    var size = reader.BsonStream.ReadInt32();
                    reader.BsonStream.Position -= sizeof(int);
                    if (!Fits(size))
                    {
                        return Cut(MongoJson.Preview(reader, type, CutCellText.PreviewChars), size, DbTypeCategory.Json);
                    }
                    return new(Json(reader, type), type, DbTypeCategory.Json, size);
                case BsonType.JavaScriptWithScope:
                    // Here too.
                    var length = reader.BsonStream.ReadInt32();
                    reader.BsonStream.Position -= sizeof(int);
                    if (!Fits(length))
                    {
                        reader.SkipValue();
                        return Cut(null, length, DbTypeCategory.Other);
                    }
                    return new(Json(reader, type), type, DbTypeCategory.Other, length);
                default:
                    throw new FormatException($"BSON type {type}.");
            }

            MongoCell Fixed(object value, DbTypeCategory category) => new(value, type, category, FixedBytes);

            MongoCell Text(string text, DbTypeCategory category)
            {
                var size = Encoding.UTF8.GetByteCount(text);
                return Fits(size) ? new(text, type, category, size) : Cut(Beginning(text, CutCellText.PreviewChars), size, category);
            }

            MongoCell Cut(string? preview, long size, DbTypeCategory category)
            {
                var cut = CutCellText.For(preview, size);
                return new(cut, type, category, cut.Length);
            }

            bool Fits(long size) => size <= SmallValueBytes || size <= bytesLeft;
        }

        private static string Json(BsonBinaryReader reader, BsonType type)
        {
            var json = new StringBuilder();
            MongoJson.Write(reader, type, json);
            return json.ToString();
        }

        // As text where JavaScript would round it.
        private static object Integer(long value)
            => value is >= -MaxSafeInteger and <= MaxSafeInteger ? value : value.ToString(CultureInfo.InvariantCulture);

        // JSON has no NaN and no infinity.
        private static object Real(double value) => double.IsFinite(value) ? value : value.ToString(CultureInfo.InvariantCulture);

        // A date that .NET has no year for is written as the literal that makes it.
        private static string Date(long milliseconds)
            => DateOf(milliseconds) is { } date ? date.ToString(DateFormat, CultureInfo.InvariantCulture)
                : string.Create(CultureInfo.InvariantCulture, $"new Date({milliseconds})");

        internal static DateTime? DateOf(long milliseconds)
            => milliseconds >= FirstDate && milliseconds <= LastDate ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime : null;

        // Only the standard kind: the older one (3) was written in several byte orders, and nothing says which.
        internal static string? UuidOf(BsonBinaryData binary)
            => binary.SubType == BsonBinarySubType.UuidStandard && binary.Bytes.Length == 16 ? new Guid(binary.Bytes, bigEndian: true).ToString() : null;

        internal static string Beginning(string text, int length)
        {
            if (text.Length <= length)
            {
                return text;
            }
            // Half of a surrogate pair at the end is not a character.
            return text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
        }

        // MongoDB's own names of the types ($type), but "document" for its "object", as in the tree (MongoFields).
        internal static string TypeName(BsonType type) => type switch
        {
            BsonType.Document => "document",
            BsonType.Boolean => "bool",
            BsonType.DateTime => "date",
            BsonType.Binary => "binData",
            BsonType.Int32 => "int",
            BsonType.Int64 => "long",
            BsonType.Decimal128 => "decimal",
            BsonType.RegularExpression => "regex",
            BsonType.JavaScript => "javascript",
            BsonType.JavaScriptWithScope => "javascriptWithScope",
            // double, string, array, undefined, objectId, null, symbol, timestamp, minKey, maxKey.
            _ => CamelCase(type.ToString())
        };

        private static string CamelCase(string name) => char.ToLowerInvariant(name[0]) + name[1..];
    }
}

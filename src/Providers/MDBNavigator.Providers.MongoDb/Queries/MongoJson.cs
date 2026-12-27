using MongoDB.Bson;
using MongoDB.Bson.IO;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.MongoDb
{
    // A nested document or list as JSON text, for a cell: MongoDB's relaxed Extended JSON, laid out as PostgreSQL shows its jsonb:
    // {"name": "Fox", "founded": {"$date": "1935-05-31T00:00:00Z"}}. The reader of commands takes it back (MongoExtendedJson).
    // Not the driver's writer: that one makes 8.0999999999999996 of 8.1, and 1970 is its first year for a readable date.
    // Straight from the bytes, so the fields keep their order and a document of 16 MB isn't built up as objects first.
    internal static class MongoJson
    {
        // A MongoDB server keeps fewer levels than this (180 were seen). Another server could send any number, and a stack overflow
        // would end the app for everyone.
        internal const int MaxDepth = 250;

        // reader: right before the value, which is of this type, and right after it at the end.
        internal static void Write(BsonBinaryReader reader, BsonType type, StringBuilder json) => Write(reader, type, json, int.MaxValue, 0);

        // The beginning of it: this many characters, for a value that is too large to show.
        internal static string Preview(BsonBinaryReader reader, BsonType type, int length)
        {
            var start = reader.GetBookmark();
            var json = new StringBuilder();
            Write(reader, type, json, length, 0);
            reader.ReturnToBookmark(start);
            reader.SkipValue();
            return MongoCellValue.Beginning(json.ToString(), length);
        }

        // False: it stopped in the middle of a document or list, because the text has maxLength characters.
        private static bool Write(BsonBinaryReader reader, BsonType type, StringBuilder json, int maxLength, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new FormatException("Too many levels.");
            }
            switch (type)
            {
                case BsonType.Document:
                    return WriteDocument(reader, json, maxLength, depth);
                case BsonType.Array:
                    return WriteArray(reader, json, maxLength, depth);
                case BsonType.String:
                    WriteText(Start(reader.ReadString()), json);
                    break;
                case BsonType.Symbol:
                    WriteTyped("$symbol", Start(reader.ReadSymbol()), json);
                    break;
                case BsonType.Boolean:
                    json.Append(reader.ReadBoolean() ? "true" : "false");
                    break;
                case BsonType.Null:
                    reader.ReadNull();
                    json.Append("null");
                    break;
                case BsonType.Undefined:
                    reader.ReadUndefined();
                    json.Append("{\"$undefined\": true}");
                    break;
                case BsonType.Int32:
                    json.Append(CultureInfo.InvariantCulture, $"{reader.ReadInt32()}");
                    break;
                case BsonType.Int64:
                    // Text keeps every digit, whatever its size.
                    json.Append(CultureInfo.InvariantCulture, $"{reader.ReadInt64()}");
                    break;
                case BsonType.Double:
                    WriteDouble(reader.ReadDouble(), json);
                    break;
                case BsonType.Decimal128:
                    WriteTyped("$numberDecimal", reader.ReadDecimal128().ToString(), json);
                    break;
                case BsonType.ObjectId:
                    WriteTyped("$oid", reader.ReadObjectId().ToString(), json);
                    break;
                case BsonType.DateTime:
                    WriteDate(reader.ReadDateTime(), json);
                    break;
                case BsonType.Binary:
                    WriteBinary(reader.ReadBinaryData(), json, maxLength);
                    break;
                case BsonType.RegularExpression:
                    var expression = reader.ReadRegularExpression();
                    json.Append("{\"$regularExpression\": {\"pattern\": ");
                    WriteText(Start(expression.Pattern), json);
                    json.Append(", \"options\": ");
                    WriteText(Start(expression.Options), json);
                    json.Append("}}");
                    break;
                case BsonType.Timestamp:
                    var timestamp = new BsonTimestamp(reader.ReadTimestamp());
                    json.Append(CultureInfo.InvariantCulture, $"{{\"$timestamp\": {{\"t\": {(uint)timestamp.Timestamp}, \"i\": {(uint)timestamp.Increment}}}}}");
                    break;
                case BsonType.JavaScript:
                    WriteTyped("$code", Start(reader.ReadJavaScript()), json);
                    break;
                case BsonType.JavaScriptWithScope:
                    json.Append("{\"$code\": ");
                    WriteText(Start(reader.ReadJavaScriptWithScope()), json);
                    json.Append(", \"$scope\": ");
                    if (!WriteDocument(reader, json, maxLength, depth))
                    {
                        return false;
                    }
                    json.Append('}');
                    break;
                case BsonType.MinKey:
                    reader.ReadMinKey();
                    json.Append("{\"$minKey\": 1}");
                    break;
                case BsonType.MaxKey:
                    reader.ReadMaxKey();
                    json.Append("{\"$maxKey\": 1}");
                    break;
                default:
                    throw new FormatException($"BSON type {type}.");
            }
            return true;

            // Nothing after maxLength is looked at, and as JSON a text can take six times its size.
            string Start(string text) => MongoCellValue.Beginning(text, maxLength);
        }

        private static bool WriteDocument(BsonBinaryReader reader, StringBuilder json, int maxLength, int depth)
        {
            json.Append('{');
            reader.ReadStartDocument();
            for (var first = true; reader.ReadBsonType() is var type && type != BsonType.EndOfDocument; first = false)
            {
                json.Append(first ? "" : ", ");
                WriteText(MongoCellValue.Beginning(reader.ReadName(), maxLength), json);
                json.Append(": ");
                if (!Write(reader, type, json, maxLength, depth + 1) || json.Length >= maxLength)
                {
                    return false;
                }
            }
            reader.ReadEndDocument();
            json.Append('}');
            return true;
        }

        private static bool WriteArray(BsonBinaryReader reader, StringBuilder json, int maxLength, int depth)
        {
            json.Append('[');
            reader.ReadStartArray();
            for (var first = true; reader.ReadBsonType() is var type && type != BsonType.EndOfDocument; first = false)
            {
                json.Append(first ? "" : ", ");
                if (!Write(reader, type, json, maxLength, depth + 1) || json.Length >= maxLength)
                {
                    return false;
                }
            }
            reader.ReadEndArray();
            json.Append(']');
            return true;
        }

        internal static void WriteText(string text, StringBuilder json)
        {
            json.Append('"');
            foreach (var c in text)
            {
                switch (c)
                {
                    case '"': json.Append("\\\""); break;
                    case '\\': json.Append("\\\\"); break;
                    case '\n': json.Append("\\n"); break;
                    case '\r': json.Append("\\r"); break;
                    case '\t': json.Append("\\t"); break;
                    case < ' ': json.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}"); break;
                    default: json.Append(c); break;
                }
            }
            json.Append('"');
        }

        private static void WriteTyped(string key, string value, StringBuilder json)
        {
            json.Append("{\"").Append(key).Append("\": ");
            WriteText(value, json);
            json.Append('}');
        }

        // The shortest text that reads back as this number. A whole one keeps its ".0", so that it is told from an int.
        private static void WriteDouble(double value, StringBuilder json)
        {
            var text = value.ToString("R", CultureInfo.InvariantCulture);
            if (!double.IsFinite(value))
            {
                WriteTyped("$numberDouble", text, json);
                return;
            }
            json.Append(text);
            if (!text.AsSpan().ContainsAny('.', 'E'))
            {
                json.Append(".0");
            }
        }

        private static void WriteDate(long milliseconds, StringBuilder json)
        {
            if (MongoCellValue.DateOf(milliseconds) is { } date)
            {
                WriteTyped("$date", date.ToString(date.Millisecond == 0 ? "yyyy-MM-ddTHH:mm:ssZ" : "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture), json);
            }
            else
            {
                json.Append(CultureInfo.InvariantCulture, $"{{\"$date\": {{\"$numberLong\": \"{milliseconds}\"}}}}");
            }
        }

        private static void WriteBinary(BsonBinaryData binary, StringBuilder json, int maxLength)
        {
            if (MongoCellValue.UuidOf(binary) is { } uuid)
            {
                WriteTyped("$uuid", uuid, json);
            }
            else
            {
                json.Append(CultureInfo.InvariantCulture, $"{{\"$binary\": {{\"base64\": \"{Convert.ToBase64String(binary.Bytes.AsSpan(0, Math.Min(binary.Bytes.Length, maxLength)))}\", \"subType\": \"{(int)binary.SubType:x2}\"}}}}");
            }
        }
    }
}

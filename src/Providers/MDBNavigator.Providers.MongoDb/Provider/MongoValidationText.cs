using MongoDB.Bson;
using MongoDB.Bson.IO;
using System.Text;

namespace MDBNavigator.Providers.MongoDb
{
    // Why a document failed the rules of its collection: "errInfo" of MongoDB's error 121, as lines to read. As it comes it is a tree with
    // the rule, the value and an operator's name on every level.
    //   year: comparison failed (rule: {"minimum": 1900}, value: 1800)
    // For the user only: it holds the document's values.
    internal static class MongoValidationText
    {
        internal const int MaxLines = 10;
        internal const string More = "… and more.";

        // Of a rule, a value or a name.
        private const int MaxLength = 200;
        // A schema has as many levels as the documents it describes. No reader follows one further down.
        private const int MaxDepth = 30;
        // Of a value: as many levels as a cell shows. The driver's own limit is 100, and a real server keeps more.
        private static readonly BsonBinaryWriterSettings Deep = new() { MaxSerializationDepth = MongoJson.MaxDepth + 2 };

        // Null for an answer without it, or with one that this doesn't understand.
        // Never throws: it runs while another error is handled (MongoErrors.Run), and that one would be lost for the driver's.
        internal static string? Read(BsonDocument answer)
        {
            try
            {
                return LinesOf(answer);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string? LinesOf(BsonDocument answer)
        {
            if (answer.GetValue("errInfo", BsonNull.Value) is not BsonDocument info || info.GetValue("details", BsonNull.Value) is not BsonDocument details)
            {
                return null;
            }
            var lines = new List<string>();
            Add(lines, "", details, null, 0);
            return lines.Count == 0 ? null : string.Join('\n', lines.Take(MaxLines).Concat(lines.Count > MaxLines ? [More] : []));
        }

        // path: of the field that this is about, "address.city" or "tags[1]"; empty for the document itself.
        private static void Add(List<string> lines, string path, BsonDocument rule, string? description, int depth)
        {
            if (lines.Count > MaxLines)
            {
                return;
            }
            var before = lines.Count;
            if (depth < MaxDepth)
            {
                // The groups first: what they say about themselves is less than what is in them.
                foreach (var property in DocumentsOf(rule, "propertiesNotSatisfied"))
                {
                    var name = Text(property, "propertyName") ?? "";
                    AddAll(lines, path.Length == 0 ? name : $"{path}.{name}", property, "details", Text(property, "description"), depth);
                }
                AddAll(lines, path, rule, "schemaRulesNotSatisfied", description, depth);
                foreach (var clause in DocumentsOf(rule, "clausesNotSatisfied").Concat(DocumentsOf(rule, "schemasNotSatisfied")))
                {
                    AddAll(lines, path, clause, "details", description, depth);
                }
                // One item of a list, or a field the schema doesn't name.
                var inner = rule.TryGetValue("itemIndex", out var index) ? $"{path}[{index}]" : Text(rule, "failingProperty") is { } failing ? $"{path}.{failing}".TrimStart('.') : path;
                AddAll(lines, inner, rule, "details", description, depth);
            }
            if (NamesIn(rule, "missingProperties") is { } missing)
            {
                lines.Add(Line(path, $"missing: {missing}"));
            }
            if (NamesIn(rule, "additionalProperties") is { } additional)
            {
                lines.Add(Line(path, $"not allowed: {additional}"));
            }
            if (lines.Count == before)
            {
                lines.Add(Line(path, Reason(rule, description)));
            }
        }

        private static void AddAll(List<string> lines, string path, BsonDocument holder, string list, string? description, int depth)
        {
            foreach (var rule in DocumentsOf(holder, list))
            {
                Add(lines, path, rule, description, depth + 1);
            }
        }

        // description: the words of whoever wrote the rule.
        private static string Reason(BsonDocument rule, string? description)
        {
            var text = new StringBuilder(description is null ? "" : MongoText.Shorten(description, MaxLength) + ": ");
            text.Append(Short(rule, "reason") ?? $"breaks the rule {Short(rule, "operatorName") ?? "of the collection"}");
            var parts = new List<string>();
            if (rule.TryGetValue("specifiedAs", out var specified))
            {
                parts.Add($"rule: {Json(specified)}");
            }
            if (rule.TryGetValue("consideredValue", out var value))
            {
                parts.Add($"value: {Json(value)}");
            }
            return parts.Count == 0 ? text.ToString() : $"{text} ({string.Join(", ", parts)})";
        }

        // A name of the user's with a line end in it must not look like a line of its own.
        private static string Line(string path, string text)
            => (path.Length == 0 ? text : $"{MongoText.Shorten(path, MaxLength)}: {text}").ReplaceLineEndings(" ");

        // The member is a list of documents, or one document alone.
        private static IEnumerable<BsonDocument> DocumentsOf(BsonDocument holder, string name) => holder.GetValue(name, BsonNull.Value) switch
        {
            BsonDocument one => [one],
            BsonArray several => several.OfType<BsonDocument>(),
            _ => []
        };

        private static string? NamesIn(BsonDocument rule, string name)
            => rule.GetValue(name, BsonNull.Value) is BsonArray { Count: > 0 } names ? MongoText.Shorten(string.Join(", ", names.Take(MaxLength)), MaxLength) : null;

        private static string? Text(BsonDocument holder, string name) => holder.GetValue(name, BsonNull.Value) is BsonString { Value.Length: > 0 } text ? text.Value : null;

        // The server's own words, which nothing but this keeps short.
        private static string? Short(BsonDocument holder, string name) => Text(holder, name) is { } text ? MongoText.Shorten(text, MaxLength) : null;

        // As a cell shows it.
        private static string Json(BsonValue value)
        {
            using var reader = new BsonBinaryReader(new MemoryStream(new BsonDocument("v", value).ToBson(writerSettings: Deep)), MongoColumns.Lenient);
            reader.ReadStartDocument();
            var type = reader.ReadBsonType();
            reader.SkipName();
            return MongoJson.Preview(reader, type, MaxLength);
        }
    }
}

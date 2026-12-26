using MongoDB.Bson;
using System.Globalization;

namespace MDBNavigator.Providers.MongoDb
{
    // MongoDB's Extended JSON (version 2, both forms): { "$oid": "…" } is the ObjectId and not a document. mongosh would store the
    // document; but this text comes from the grid, from Compass or from mongoexport, and nobody means a document by it.
    internal static class MongoExtendedJson
    {
        private const string OldType = " is a type MongoDB no longer uses, and isn't read here.";

        private static readonly Dictionary<string, (string Example, Func<BsonValue, BsonValue?> Read)> Types = new(StringComparer.Ordinal)
        {
            ["$oid"] = ("{ $oid: \"64a1b2c3d4e5f60718293a4b\" }", value => Text(value) is { } text && MongoConstructors.IsObjectId(text) ? ObjectId.Parse(text) : null),
            ["$date"] = ("{ $date: \"2026-01-31T18:30:00Z\" }", value => value switch
            {
                BsonString text => MongoDates.Read(text.Value),
                // The canonical form: { $date: { $numberLong: "…" } }, already read.
                BsonInt64 milliseconds => new BsonDateTime(milliseconds.Value),
                _ => null
            }),
            ["$numberInt"] = ("{ $numberInt: \"5\" }", value => MongoConstructors.WholeNumber(Text(value)) is >= int.MinValue and <= int.MaxValue and var number ? new BsonInt32((int)number) : null),
            ["$numberLong"] = ("{ $numberLong: \"5\" }", value => MongoConstructors.WholeNumber(Text(value)) is { } number ? new BsonInt64(number) : null),
            ["$numberDouble"] = ("{ $numberDouble: \"1.5\" }", value => MongoConstructors.Double(Text(value))),
            ["$numberDecimal"] = ("{ $numberDecimal: \"1.50\" }", value => MongoConstructors.Decimal(Text(value))),
            ["$uuid"] = ("{ $uuid: \"00112233-4455-6677-8899-aabbccddeeff\" }", value => MongoConstructors.Uuid(Text(value))),
            ["$binary"] = ("{ $binary: { base64: \"AQID\", subType: \"00\" } }", Binary),
            ["$timestamp"] = ("{ $timestamp: { t: 1767225600, i: 1 } }", value => Pair(value, "t", "i") is var (t, i) ? MongoConstructors.Timestamp(t, i) : null),
            ["$regularExpression"] = ("{ $regularExpression: { pattern: \"^a\", options: \"i\" } }", RegularExpression),
            ["$minKey"] = ("{ $minKey: 1 }", value => value == 1 ? BsonMinKey.Value : null),
            ["$maxKey"] = ("{ $maxKey: 1 }", value => value == 1 ? BsonMaxKey.Value : null),
            ["$symbol"] = ("", _ => null),
            ["$undefined"] = ("", _ => null),
            ["$dbPointer"] = ("", _ => null)
        };

        // Without the old types, which are only here to be refused.
        internal static IEnumerable<string> Keys => Types.Where(type => type.Value.Example.Length > 0).Select(type => type.Key);

        internal static bool IsKey(string key) => Types.ContainsKey(key);

        // document: has such a key. offset: the first one's place.
        internal static BsonValue Read(BsonDocument document, int offset)
        {
            var key = document.Names.First(IsKey);
            var (example, read) = Types[key];
            if (example.Length == 0)
            {
                throw new MongoScriptException(key + OldType, offset);
            }
            return (document.ElementCount == 1 ? read(document[0]) : null)
                ?? throw new MongoScriptException($"{key} stands for one value of its own, and is written {example}.", offset);
        }

        private static string? Text(BsonValue value) => (value as BsonString)?.Value;

        // The two members of a document that has just these.
        private static (BsonValue First, BsonValue Second)? Pair(BsonValue value, string first, string second)
            => value is BsonDocument { ElementCount: 2 } document && document.Contains(first) && document.Contains(second)
                ? (document[first], document[second])
                : null;

        private static BsonBinaryData? Binary(BsonValue value)
            => Pair(value, "base64", "subType") is ({ IsString: true } bytes, { IsString: true } type) && type.AsString.Length is 1 or 2
                && int.TryParse(type.AsString, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var subType)
                    ? MongoConstructors.Binary(subType, bytes.AsString)
                    : null;

        // These options are MongoDB's, x and l among them, and not the flags of a literal.
        private static BsonRegularExpression? RegularExpression(BsonValue value)
            => Pair(value, "pattern", "options") is ({ IsString: true } pattern, { IsString: true } options) && !pattern.AsString.Contains('\0')
                && options.AsString.All("ilmsux".Contains) && options.AsString.Distinct().Count() == options.AsString.Length
                    ? new BsonRegularExpression(pattern.AsString, options.AsString)
                    : null;
    }
}

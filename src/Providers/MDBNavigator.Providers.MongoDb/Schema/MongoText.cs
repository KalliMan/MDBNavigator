using MDBNavigator.Providers.Abstractions.Schema;
using MongoDB.Bson;
using MongoDB.Bson.IO;

namespace MDBNavigator.Providers.MongoDb
{
    // Indexes and the stages of a view, as text for the tree.
    internal static class MongoText
    {
        internal const int MaxStages = 50;
        // Also of a name: a field's or an index's can be megabytes long.
        internal const int MaxLength = 1000;

        internal const string TooDeep = "(nested too deeply to show)";

        private static readonly JsonWriterSettings Json = new() { OutputMode = JsonOutputMode.RelaxedExtendedJson };

        // What every index has, or what is shown elsewhere, or what the server adds by itself.
        private static readonly HashSet<string> NotShown = ["v", "key", "name", "ns", "unique", "background", "weights", "textIndexVersion", "2dsphereIndexVersion"];

        internal static List<TableIndex> Indexes(IReadOnlyList<BsonDocument> indexes)
        {
            var shown = new Dictionary<string, int>(StringComparer.Ordinal);
            return indexes.Select(index => Index(index, shown)).ToList();
        }

        // A name in the tree, which tells its entries apart by it: of two long ones with the same beginning, the second one gets a number.
        // shown: the names so far, and how often each came.
        internal static string Name(string name, Dictionary<string, int> shown)
        {
            var text = Shorten(name);
            var times = shown[text] = shown.GetValueOrDefault(text) + 1;
            return times == 1 ? text : $"{text} ({times})";
        }

        private static TableIndex Index(BsonDocument index, Dictionary<string, int> shown)
        {
            var name = index["name"].AsString;
            // _id_ is unique too, but the server doesn't say so.
            var isId = name == "_id_";
            var isUnique = isId || index.GetValue("unique", false).ToBoolean();
            // A text index names its fields only in "weights"; its key is the server's own (_fts, _ftsx).
            var keys = index["key"].AsBsonDocument.Where(key => key.Name != "_ftsx")
                .SelectMany(key => key.Name == "_fts" ? index.GetValue("weights", new BsonDocument()).AsBsonDocument.Names.Select(field => $"{field}: text") : [Pair(key)]);
            var options = index.Where(option => !NotShown.Contains(option.Name)).Select(Pair).ToList();
            return new TableIndex
            {
                IndexName = Name(name, shown),
                IsUnique = isUnique,
                IndexType = isId ? IndexType.PrimaryKey : isUnique ? IndexType.Unique : IndexType.Regular,
                Detail = Shorten(string.Join(", ", keys) + (options.Count == 0 ? "" : $" ({string.Join(", ", options)})"))
            };
        }

        internal static List<string> Stages(BsonArray pipeline)
        {
            var stages = pipeline.Take(MaxStages).Select(stage => Shorten(JsonOf(stage))).ToList();
            if (pipeline.Count > MaxStages)
            {
                stages.Add($"… and {pipeline.Count - MaxStages} more");
            }
            return stages;
        }

        // Without quotes around a plain text: "title: 1", "loc: 2dsphere", "expireAfterSeconds: 3600".
        private static string Pair(BsonElement element)
            => $"{element.Name}: {(element.Value.IsString ? element.Value.AsString : JsonOf(element.Value))}";

        // The driver writes at most a hundred levels and throws then; a server keeps more. One such stage must not hide a whole list of views.
        internal static string JsonOf(BsonValue value)
        {
            try
            {
                return value.ToJson(Json);
            }
            catch (BsonSerializationException)
            {
                return TooDeep;
            }
        }

        // The mark at the end says that there was more.
        internal static string Shorten(string text, int length = MaxLength)
        {
            if (text.Length <= length)
            {
                return text;
            }
            // Not in the middle of a character.
            return text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)] + "…";
        }
    }
}

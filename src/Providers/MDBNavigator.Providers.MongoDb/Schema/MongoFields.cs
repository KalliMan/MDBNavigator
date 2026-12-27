using MDBNavigator.Providers.Abstractions.Schema;
using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // A collection has no columns: its top-level fields are read from a sample of its documents.
    internal static class MongoFields
    {
        // More than anyone reads in a tree. A collection that uses values as field names (one per customer, say) can have any number.
        internal const int MaxFields = 1000;

        internal const string Mixed = "mixed";
        internal const string Null = "null";
        internal const string Unknown = "unknown";

        // The server sends only each field's name and its type, never a value: a document can be 16 MB.
        internal static BsonDocument Projection => BsonDocument.Parse(
            "{ _id: 0, f: { $map: { input: { $objectToArray: '$$ROOT' }, as: 'x', in: { k: '$$x.k', t: { $type: '$$x.v' } } } } }");

        // Name: as it is in the documents, however long. Count: how many documents of the sample have it.
        internal sealed record Field(string Name, string Type, int Count);

        // For the tree, with names that aren't too long to show.
        internal static List<TableColumn> From(IReadOnlyList<BsonDocument> sample)
        {
            var shown = new Dictionary<string, int>(StringComparer.Ordinal);
            // Nullable: nothing in a collection promises a field.
            return Read(sample).Select(field => new TableColumn
            {
                ColumnName = MongoText.Name(field.Name, shown), DataType = field.Type, IsNullable = true, SampleCount = field.Count
            }).ToList();
        }

        // sample: the answers to Projection. _id first, then in the order the fields first appear. A field with values of several types is
        // "mixed"; null counts only when there is nothing else, because a missing value says nothing about the type.
        internal static List<Field> Read(IReadOnlyList<BsonDocument> sample)
        {
            var fields = new List<Field>();
            var places = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var field in sample.SelectMany(document => document["f"].AsBsonArray))
            {
                var name = field["k"].AsString;
                var type = TypeName(field["t"].AsString);
                if (places.TryGetValue(name, out var place))
                {
                    var known = fields[place];
                    fields[place] = known with { Count = known.Count + 1, Type = Merged(known.Type, type) };
                }
                else if (fields.Count < MaxFields)
                {
                    places.Add(name, fields.Count);
                    fields.Add(new Field(name, type, 1));
                }
            }
            return fields.OrderBy(field => field.Name == "_id" ? 0 : 1).ToList();
        }

        internal static string Merged(string known, string type) => known == type || type == Null ? known : known == Null ? type : Mixed;

        // MongoDB's own names of the types ($type), but "document" for its "object". Every name a server can give: what else it answers is
        // no type, and could be a text for the assistant, whose prompt has these names.
        internal static string TypeName(string type) => type == "object" ? "document" : Types.Contains(type) ? type : Unknown;

        private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
        {
            "double", "string", "array", "binData", "undefined", "objectId", "bool", "date", "null", "regex", "dbPointer", "javascript", "symbol",
            "javascriptWithScope", "int", "timestamp", "long", "decimal", "minKey", "maxKey"
        };
    }
}

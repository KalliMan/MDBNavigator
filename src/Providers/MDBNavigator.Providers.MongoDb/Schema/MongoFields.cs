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
        private const string Null = "null";

        // The server sends only each field's name and its type, never a value: a document can be 16 MB.
        internal static BsonDocument Projection => BsonDocument.Parse(
            "{ _id: 0, f: { $map: { input: { $objectToArray: '$$ROOT' }, as: 'x', in: { k: '$$x.k', t: { $type: '$$x.v' } } } } }");

        // sample: the answers to Projection. _id first, then in the order the fields first appear. A field with values of several types is
        // "mixed"; null counts only when there is nothing else, because a missing value says nothing about the type.
        internal static List<TableColumn> From(IReadOnlyList<BsonDocument> sample)
        {
            var fields = new List<TableColumn>();
            var byName = new Dictionary<string, TableColumn>(StringComparer.Ordinal);
            var shown = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var field in sample.SelectMany(document => document["f"].AsBsonArray))
            {
                var name = field["k"].AsString;
                var type = MongoText.Shorten(TypeName(field["t"].AsString));
                if (byName.TryGetValue(name, out var known))
                {
                    known.SampleCount++;
                    known.DataType = known.DataType == type || type == Null ? known.DataType : known.DataType == Null ? type : Mixed;
                }
                else if (fields.Count < MaxFields)
                {
                    // Nullable: nothing in a collection promises a field.
                    known = new TableColumn { ColumnName = MongoText.Name(name, shown), DataType = type, IsNullable = true, SampleCount = 1 };
                    byName.Add(name, known);
                    fields.Add(known);
                }
            }
            return fields.OrderBy(field => field.ColumnName == "_id" ? 0 : 1).ToList();
        }

        // MongoDB's own names of the types ($type), but "document" for its "object".
        internal static string TypeName(string type) => type == "object" ? "document" : type;
    }
}

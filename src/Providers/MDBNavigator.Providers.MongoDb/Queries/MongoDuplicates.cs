using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // What is in the way of a unique index that wasn't made: a command that lists the values which several documents have. The server names
    // only the first of them, and FerretDB none.
    internal static class MongoDuplicates
    {
        // Nobody would read a longer one.
        private const int MaxLength = 2000;

        // The hint, with the command where there can be one.
        internal static string Hint(MongoCreateIndex index)
            => Command(index) is { } command ? $"{MongoErrorHints.DuplicatesInTheWay} This lists them, and a document without a field counts as one with null: {command}" : MongoErrorHints.DuplicatesInTheWay;

        // Null for keys that aren't the fields' own values (text, a place, a wildcard).
        internal static string? Command(MongoCreateIndex index)
        {
            var fields = index.Keys.Names.ToList();
            if (index.Keys.Values.Any(kind => !kind.IsNumeric) || fields.Any(field => field.Contains('$')))
            {
                return null;
            }
            var stages = new BsonArray();
            // Such an index leaves documents out, and those can't be in the way.
            if (index.Options.TryGetValue("partialFilterExpression", out var filter))
            {
                stages.Add(new BsonDocument("$match", filter));
            }
            if (index.Options.GetValue("sparse", false) == true)
            {
                var there = fields.Select(field => new BsonDocument(field, new BsonDocument("$exists", true))).ToList();
                stages.Add(new BsonDocument("$match", there.Count == 1 ? there[0] : new BsonDocument("$or", new BsonArray(there))));
            }
            stages.Add(new BsonDocument("$group", new BsonDocument { { "_id", Values(fields) }, { "count", new BsonDocument("$sum", 1) } }));
            stages.Add(new BsonDocument("$match", new BsonDocument("count", new BsonDocument("$gt", 1))));
            var options = index.Options.TryGetValue("collation", out var collation) ? $", {MongoLiterals.InOneLine(new BsonDocument("collation", collation))}" : "";
            var command = $"{MongoNames.Collection(index.Collection)}.aggregate({MongoLiterals.InOneLine(stages)}{options})";
            return command.Length <= MaxLength ? command : null;
        }

        // One field as it is, several as a document, in which MongoDB would otherwise tell a missing field from null; an index doesn't. The
        // names in there can't have dots.
        private static BsonValue Values(List<string> fields)
        {
            if (fields.Count == 1)
            {
                return "$" + fields[0];
            }
            var values = new BsonDocument();
            foreach (var field in fields)
            {
                var name = field.Replace('.', '_');
                while (values.Contains(name))
                {
                    name += "_";
                }
                values.Add(name, new BsonDocument("$ifNull", new BsonArray { "$" + field, BsonNull.Value }));
            }
            return values;
        }
    }
}

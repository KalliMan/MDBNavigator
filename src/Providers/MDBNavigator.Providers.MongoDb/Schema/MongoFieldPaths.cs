using MongoDB.Bson;
using System.Globalization;

namespace MDBNavigator.Providers.MongoDb
{
    // The fields of a collection as a command names them, for autocomplete and the assistant: with those inside documents and lists of
    // documents, "address.city". The tree has the top ones only (MongoFields).
    internal static class MongoFieldPaths
    {
        // address.geo.lat: deeper ones are left out.
        internal const int Levels = 3;

        // Of each list. The next ones hardly ever have other fields.
        private const int ListItems = 10;

        // Nobody goes through more, and all of them go into the assistant's prompt.
        internal const int MaxFields = 500;

        // A document inside with more different names than this uses values as names, one for each customer or day. Those aren't fields.
        internal const int MaxInside = 50;

        private const int MaxPathLength = 200;

        // Only names and types come, as for the tree. f: the fields inside a document. a: those of each item of a list.
        // FerretDB calculates every branch of a $cond or $switch, so what isn't a document is made an empty one first.
        internal static readonly BsonDocument Projection = new() { { "_id", 0 }, { "f", FieldsOf("$$ROOT", Levels - 1) } };

        private static BsonDocument FieldsOf(string value, int levels)
        {
            var (field, item) = ($"$$x{levels}", $"$$e{levels}");
            var parts = new BsonDocument { { "k", field + ".k" }, { "t", new BsonDocument("$type", field + ".v") } };
            if (levels > 0)
            {
                parts.Add("f", FieldsOf(field + ".v", levels - 1));
                var items = Conditional(new BsonDocument("$isArray", field + ".v"), field + ".v", new BsonArray());
                parts.Add("a", Map(new BsonDocument("$slice", new BsonArray { items, ListItems }), item, FieldsOf(item, levels - 1)));
            }
            var isDocument = new BsonDocument("$eq", new BsonArray { new BsonDocument("$type", value), "object" });
            return Map(new BsonDocument("$objectToArray", Conditional(isDocument, value, new BsonDocument())), field, parts);
        }

        private static BsonDocument Map(BsonValue input, string variable, BsonValue each)
            => new("$map", new BsonDocument { { "input", input }, { "as", variable[2..] }, { "in", each } });

        private static BsonDocument Conditional(BsonValue condition, BsonValue yes, BsonValue no) => new("$cond", new BsonArray { condition, yes, no });

        // Path: "address.city". Type: as in the tree.
        internal sealed record Field(string Path, string Type);

        private sealed class Node(string path)
        {
            internal string Path { get; } = path;
            internal string Type { get; set; } = MongoFields.Null;
            internal List<Node> Inside { get; } = [];
            internal Dictionary<string, Node> ByName { get; } = new(StringComparer.Ordinal);
        }

        // sample: the answers to Projection. In the order the fields first appear, _id first, and what is inside a field right behind it.
        // isCut: there are more than fit. Those of a deeper level are left out first.
        internal static List<Field> Read(IReadOnlyList<BsonDocument> sample, out bool isCut)
        {
            var root = new Node("");
            foreach (var document in sample)
            {
                Add(root, document["f"].AsBsonArray, Levels);
            }
            var ordered = root.Inside.OrderBy(node => node.Path == "_id" ? 0 : 1).ToList();

            var taken = new HashSet<Node>();
            isCut = false;
            for (var level = ordered; level.Count > 0 && !isCut; level = [.. level.SelectMany(FieldsInside)])
            {
                isCut = level.Count > MaxFields - taken.Count;
                taken.UnionWith(level.Take(MaxFields - taken.Count));
            }
            var fields = new List<Field>(taken.Count);
            List(ordered);
            return fields;

            void List(IEnumerable<Node> nodes)
            {
                foreach (var node in nodes.Where(taken.Contains))
                {
                    fields.Add(new Field(node.Path, node.Type));
                    List(FieldsInside(node));
                }
            }
        }

        private static List<Node> FieldsInside(Node node) => node.Inside.Count > MaxInside ? [] : node.Inside;

        private static void Add(Node parent, BsonArray fields, int levels)
        {
            foreach (var field in fields)
            {
                var name = field["k"].AsString;
                var path = parent.Path.Length == 0 ? name : $"{parent.Path}.{name}";
                if (!CanBeNamed(name) || path.Length > MaxPathLength)
                {
                    continue;
                }
                if (!parent.ByName.TryGetValue(name, out var node))
                {
                    node = new Node(path);
                    parent.ByName.Add(name, node);
                    parent.Inside.Add(node);
                }
                node.Type = MongoFields.Merged(node.Type, MongoFields.TypeName(field["t"].AsString));
                if (levels > 1)
                {
                    Add(node, field["f"].AsBsonArray, levels - 1);
                    foreach (var item in field["a"].AsBsonArray)
                    {
                        Add(node, item.AsBsonArray, levels - 1);
                    }
                }
            }
        }

        // A name with a dot reads as a path, and one with $ as an operator, so no command finds such a field by its name.
        private static bool CanBeNamed(string name) => name.Length > 0 && name[0] != '$' && !name.Contains('.') && IsShowable(name);

        // On one line, and nothing in it that nobody sees: the names are somebody else's, and in the assistant's prompt a line break could look
        // like a part of it.
        internal static bool IsShowable(string name) => name.All(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));

        // A document can use a value as a name: an email, a number, an id. Only what looks like a name goes to the assistant.
        internal static bool IsName(string path) => path.Split('.').All(part => (char.IsLetter(part[0]) || part[0] == '_') && part.All(c => char.IsLetterOrDigit(c) || c is '_' or '$')
            && !(part.Length >= 24 && part.All(char.IsAsciiHexDigit)));
    }
}

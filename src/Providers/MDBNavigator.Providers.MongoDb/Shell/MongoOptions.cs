using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // The options a method takes in its last argument. An unknown one is an error, where mongosh passes it on or drops it without a word:
    // { upser: true } would then do something else than its author believes.
    internal static class MongoOptions
    {
        private enum Kind { Flag, Text, WholeNumber, Number, Document, Documents, TextOrDocument, BeforeOrAfter }

        private static readonly Dictionary<string, Kind> Updating = new(StringComparer.Ordinal)
        {
            ["upsert"] = Kind.Flag, ["arrayFilters"] = Kind.Documents, ["collation"] = Kind.Document, ["hint"] = Kind.TextOrDocument
        };

        private static readonly Dictionary<string, Kind> FindingOne = new(StringComparer.Ordinal)
        {
            ["projection"] = Kind.Document, ["sort"] = Kind.Document, ["collation"] = Kind.Document, ["hint"] = Kind.TextOrDocument, ["maxTimeMS"] = Kind.WholeNumber
        };

        // The older names are the mongo shell's and the Node driver's.
        private static readonly Dictionary<string, Kind> FindingOneToChange = new(FindingOne, StringComparer.Ordinal)
        {
            ["upsert"] = Kind.Flag, ["returnDocument"] = Kind.BeforeOrAfter, ["returnNewDocument"] = Kind.Flag, ["returnOriginal"] = Kind.Flag
        };

        private static readonly Dictionary<string, Dictionary<string, Kind>> ByMethod = new(StringComparer.Ordinal)
        {
            ["aggregate"] = new(StringComparer.Ordinal)
            {
                ["allowDiskUse"] = Kind.Flag, ["maxTimeMS"] = Kind.WholeNumber, ["collation"] = Kind.Document, ["hint"] = Kind.TextOrDocument, ["let"] = Kind.Document
            },
            ["insertMany"] = new(StringComparer.Ordinal) { ["ordered"] = Kind.Flag },
            ["updateOne"] = Updating,
            ["updateMany"] = Updating,
            ["replaceOne"] = new(StringComparer.Ordinal) { ["upsert"] = Kind.Flag, ["collation"] = Kind.Document, ["hint"] = Kind.TextOrDocument },
            ["findOneAndUpdate"] = new(FindingOneToChange, StringComparer.Ordinal) { ["arrayFilters"] = Kind.Documents },
            ["findOneAndReplace"] = FindingOneToChange,
            ["findOneAndDelete"] = FindingOne,
            ["createIndex"] = new(StringComparer.Ordinal)
            {
                ["name"] = Kind.Text, ["unique"] = Kind.Flag, ["sparse"] = Kind.Flag, ["hidden"] = Kind.Flag, ["background"] = Kind.Flag,
                ["expireAfterSeconds"] = Kind.WholeNumber, ["partialFilterExpression"] = Kind.Document, ["collation"] = Kind.Document,
                ["weights"] = Kind.Document, ["default_language"] = Kind.Text, ["language_override"] = Kind.Text, ["wildcardProjection"] = Kind.Document,
                ["bits"] = Kind.WholeNumber, ["min"] = Kind.Number, ["max"] = Kind.Number
            },
            ["createCollection"] = new(StringComparer.Ordinal) { ["collation"] = Kind.Document }
        };

        // "updateOne.upsert". For the test that compares them with the editor's words (mongoWords.ts in the UI).
        internal static IEnumerable<string> Names => ByMethod.SelectMany(method => method.Value.Keys.Select(option => $"{method.Key}.{option}"));

        // For the assistant.
        internal static IReadOnlyDictionary<string, IEnumerable<string>> ByMethodNames => ByMethod.ToDictionary(method => method.Key, method => method.Value.Keys.AsEnumerable());

        // argument: null when the user gave none.
        internal static BsonDocument Read(string method, MongoArgument? argument)
        {
            var options = new BsonDocument();
            if (argument is null)
            {
                return options;
            }
            if (argument.Value is not BsonDocument given)
            {
                throw new MongoScriptException($"The options of {method} are a document in braces, such as {{ {ByMethod[method].Keys.First()}: … }}.", argument.Offset);
            }
            var known = ByMethod[method];
            string? returning = null;
            for (var i = 0; i < given.ElementCount; i++)
            {
                var option = given.GetElement(i);
                if (!known.TryGetValue(option.Name, out var kind))
                {
                    throw new MongoScriptException($"{method} has no option {MongoWords.Quoted(option.Name)} here."
                        + (MongoWords.Nearest(option.Name, known.Keys) is { } near ? $" Did you mean {near}?" : $" It takes: {string.Join(", ", known.Keys)}."), argument.Members[i]);
                }
                if (option.Name.StartsWith("return", StringComparison.Ordinal))
                {
                    // They could say the opposite of each other.
                    returning = returning is null ? option.Name
                        : throw new MongoScriptException($"{returning} and {option.Name} say the same thing in two ways. Write only one of them.", argument.Members[i]);
                }
                Add(options, option.Name, Checked(kind, option.Value)
                    ?? throw new MongoScriptException($"The option {option.Name} is {Described(kind)}.", argument.Members[i]));
            }
            return options;
        }

        // An option as a server keeps it, in the kind it is written: there unique can be 1, and a whole number a double.
        // Null for one that the method doesn't take.
        internal static BsonValue? FromServer(string method, string name, BsonValue value)
            => !ByMethod[method].TryGetValue(name, out var kind) ? null
                : kind == Kind.Flag && value.IsNumeric ? value.ToBoolean()
                : kind == Kind.Number && value is BsonDouble number ? MongoNumbers.FromDouble(number.Value)
                : Checked(kind, value) ?? value;

        private static void Add(BsonDocument options, string name, BsonValue value)
        {
            switch (name)
            {
                case "returnNewDocument":
                    options["returnDocument"] = value.AsBoolean ? "after" : "before";
                    break;
                case "returnOriginal":
                    options["returnDocument"] = value.AsBoolean ? "before" : "after";
                    break;
                // No server has done anything with it since MongoDB 4.2.
                case "background":
                    break;
                // 0 is "no limit", which the app doesn't give.
                case "maxTimeMS" when value == 0:
                    break;
                default:
                    options[name] = value;
                    break;
            }
        }

        // The value as it goes to the driver; null when it is of another kind.
        private static BsonValue? Checked(Kind kind, BsonValue value) => kind switch
        {
            Kind.Flag => value.IsBoolean ? value : null,
            Kind.Text => value.IsString ? value : null,
            Kind.WholeNumber => MongoNumbers.AsLong(value) is >= 0 and <= int.MaxValue and var number ? new BsonInt32((int)number) : null,
            Kind.Number => value.IsNumeric ? value : null,
            Kind.Document => value.IsBsonDocument ? value : null,
            Kind.Documents => value is BsonArray items && items.All(item => item.IsBsonDocument) ? value : null,
            Kind.TextOrDocument => value.IsString || value.IsBsonDocument ? value : null,
            Kind.BeforeOrAfter => value == "before" || value == "after" ? value : null,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        private static string Described(Kind kind) => kind switch
        {
            Kind.Flag => "true or false",
            Kind.Text => "a text in quotes",
            Kind.WholeNumber => "a whole number, 0 or more",
            Kind.Number => "a number",
            Kind.Document => "a document in braces",
            Kind.Documents => "a list of documents, such as [{ … }]",
            Kind.TextOrDocument => "the name of an index in quotes, or its keys in braces",
            Kind.BeforeOrAfter => "\"before\" or \"after\"",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }
}

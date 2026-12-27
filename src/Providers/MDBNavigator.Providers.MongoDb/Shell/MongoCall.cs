using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // One call of a method, with its arguments in the kinds that the methods need. Each error is at the argument it is about; for a missing
    // one at the method's name.
    internal sealed class MongoCall
    {
        internal const string EmptyUpdate = "This update is empty, so it would change nothing. An operator needs its fields, such as { $set: { year: 2006 } }.";

        private readonly IReadOnlyList<MongoArgument> _arguments;
        private readonly int _offset;

        // usage: how the call is written, for a wrong number of arguments. offset: the method name's place.
        internal MongoCall(string method, string usage, int min, int max, int offset, IReadOnlyList<MongoArgument> arguments)
        {
            Method = method;
            _arguments = arguments;
            _offset = offset;
            if (arguments.Count < min)
            {
                throw new MongoScriptException($"Something is missing in the brackets: {usage}.", offset);
            }
            if (arguments.Count > max)
            {
                throw new MongoScriptException(max == 0 ? $"Nothing goes into these brackets: {usage}." : $"That is more than {method} takes: {usage}.", arguments[max].Offset);
            }
        }

        internal string Method { get; }

        internal int Count => _arguments.Count;

        internal int Offset(int index) => _arguments[index].Offset;

        // Of one item of a list.
        internal int Offset(int index, int item) => _arguments[index].Members[item];

        internal BsonValue Value(int index) => _arguments[index].Value;

        internal bool IsText(int index) => index < Count && _arguments[index].Value.IsString;

        internal BsonDocument Document(int index, string what)
            => _arguments[index].Value as BsonDocument ?? throw Wrong(index, $"{what} of {Method} is a document in braces, such as {{ year: 2006 }}.");

        // An empty document when the argument isn't there.
        internal BsonDocument Filter(int index = 0) => index < Count ? Document(index, "The filter") : [];

        internal string Text(int index, string what)
            => (_arguments[index].Value as BsonString)?.Value ?? throw Wrong(index, $"{what} is a text in quotes.");

        internal string CollectionName(int index, string what)
        {
            var name = Text(index, what);
            return MongoCommandReader.IsCollectionName(name) ? name : throw Wrong(index, MongoCommandReader.BadCollectionName);
        }

        internal IReadOnlyList<BsonDocument> Documents(int index, string what)
        {
            var argument = _arguments[index];
            if (argument.Value is not BsonArray items)
            {
                throw Wrong(index, $"{what} in square brackets, such as [{{ … }}, {{ … }}].");
            }
            var documents = new List<BsonDocument>(items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                documents.Add(items[i] as BsonDocument ?? throw new MongoScriptException("Each of these is a document in braces.", argument.Members[i]));
            }
            return documents;
        }

        // The arguments themselves as a pipeline: aggregate({ $match: … }, { $limit: 5 }).
        internal IReadOnlyList<BsonDocument> AllDocuments(string what) => [.. Enumerable.Range(0, Count).Select(i => Document(i, what))];

        internal BsonDocument Options(int index) => MongoOptions.Read(Method, index < Count ? _arguments[index] : null);

        // 0 is "none" to MongoDB, for every number that a method takes: null.
        internal int? Number(int index = 0)
        {
            var number = MongoNumbers.AsLong(_arguments[index].Value) is >= 0 and <= int.MaxValue and var whole ? (int)whole
                : throw Wrong(index, $"{Method} takes a whole number, 0 or more.");
            return number == 0 ? null : number;
        }

        // An index: its name, or its keys.
        internal BsonValue Index(int index = 0)
            => _arguments[index].Value is { IsString: true } or { IsBsonDocument: true } ? _arguments[index].Value
                : throw Wrong(index, $"{Method} takes the name of an index in quotes, or its keys in braces.");

        // What an update does: operators, or a pipeline. Both servers take an empty one and change nothing, without a word. With upsert it
        // still has a use: it makes a document of the filter.
        internal BsonValue Update(int index, BsonDocument options)
        {
            var mayBeEmpty = options.GetValue("upsert", false).AsBoolean;
            if (_arguments[index].Value is BsonArray)
            {
                var stages = Documents(index, "The stages of an update are");
                return stages.Count > 0 || mayBeEmpty ? new BsonArray(stages) : throw Wrong(index, EmptyUpdate);
            }
            var update = Document(index, "The update");
            if (!mayBeEmpty && update.ElementCount > 0 && update.All(operation => operation.Name.StartsWith('$') && operation.Value is BsonDocument { ElementCount: 0 }))
            {
                throw Wrong(index, EmptyUpdate);
            }
            var plain = update.Names.ToList().FindIndex(name => !name.StartsWith('$'));
            return update.ElementCount > 0 && plain < 0 ? update
                : throw new MongoScriptException($"{Method} needs update operators, such as {{ $set: {{ year: 2006 }} }}. To put a whole new document in the place of one, use replaceOne.",
                    plain < 0 ? Offset(index) : _arguments[index].Members[plain]);
        }

        // The opposite of Update.
        internal BsonDocument Replacement(int index)
        {
            var document = Document(index, "The new document");
            var update = document.Names.ToList().FindIndex(name => name.StartsWith('$'));
            return update < 0 ? document
                : throw new MongoScriptException($"{Method} takes a whole new document, without update operators. For those, use {(Method == "replaceOne" ? "updateOne" : "findOneAndUpdate")}.",
                    _arguments[index].Members[update]);
        }

        // The keys of a new index.
        internal BsonDocument IndexKeys(int index)
        {
            const string Example = "The keys of an index are a document with 1, -1 or a kind of index for each field, such as { year: -1, title: 1 }.";
            if (_arguments[index].Value is not BsonDocument { ElementCount: > 0 } keys)
            {
                throw Wrong(index, Example);
            }
            for (var i = 0; i < keys.ElementCount; i++)
            {
                if (!keys[i].IsString && !(keys[i].IsNumeric && keys[i] != 0))
                {
                    throw new MongoScriptException(Example, _arguments[index].Members[i]);
                }
            }
            return keys;
        }

        internal MongoScriptException Wrong(int index, string message) => new(message, _arguments[index].Offset);

        // Of what the call is about, which can be before it: at its first argument, or at its name.
        internal MongoScriptException Wrong(string message) => new(message, Count > 0 ? Offset(0) : _offset);
    }
}

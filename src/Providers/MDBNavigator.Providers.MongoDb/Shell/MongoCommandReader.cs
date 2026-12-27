using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // Reads one statement: db, the collection, the method with its arguments, and what follows a find or an aggregate. A method is an entry
    // in one of the tables below, and a new one is nothing more than that and its record in MongoCommand.cs.
    internal sealed class MongoCommandReader
    {
        internal const string BadCollectionName = "The name of a collection can't be empty, and can't have a $ or a zero character in it.";
        internal const string PlainNameExpected = "A name is missing here. A collection whose name isn't a plain word (one with a \"-\", a blank or a digit in front) is written db.getCollection(\"my-films\").";
        internal const string OnlyCollection = "This is only a collection. What to do with it is missing, such as .find().";
        internal const string NoCommand = "This is only the database. A command is missing, such as db.films.find() or db.getCollectionNames().";
        internal const string NoOutputInFilter = "$out and $merge are stages of aggregate. They can't be anywhere in the filter of a count.";
        internal const string EndExpected = "The command is over here. The next one begins in a new line, or after a \";\".";

        // Usage: with the brackets, as in the messages.
        private sealed record Method(string Usage, int Min, int Max, Func<string, MongoCall, MongoCommand> Read);

        private static readonly Dictionary<string, Method> OfCollection = new(StringComparer.Ordinal)
        {
            ["find"] = new("find(filter, projection)", 0, 2, Find),
            ["findOne"] = new("findOne(filter, projection)", 0, 2, (name, call) => Find(name, call) with { Limit = 1 }),
            ["aggregate"] = new("aggregate([stages], options)", 0, int.MaxValue, Aggregate),
            ["countDocuments"] = new("countDocuments(filter)", 0, 1, (name, call) => Counting(new(name, call.Filter()), call)),
            ["estimatedDocumentCount"] = new("estimatedDocumentCount()", 0, 0, (name, _) => new MongoEstimatedCount(name)),
            // Deprecated in mongosh, and what everybody types.
            ["count"] = new("count(filter)", 0, 1, (name, call) => call.Count == 0 ? new MongoEstimatedCount(name) : Counting(new(name, call.Filter()), call)),
            ["distinct"] = new("distinct(\"field\", filter)", 1, 2, (name, call) => new MongoDistinct(name, call.Text(0, "The field of distinct"), call.Filter(1))),
            ["getIndexes"] = new("getIndexes()", 0, 0, (name, _) => new MongoGetIndexes(name)),
            ["insertOne"] = new("insertOne(document)", 1, 1, (name, call) => new MongoInsertOne(name, call.Document(0, "The document"))),
            ["insertMany"] = new("insertMany([documents], options)", 1, 2, InsertMany),
            ["updateOne"] = new("updateOne(filter, update, options)", 2, 3, (name, call) => Update(name, many: false, call)),
            ["updateMany"] = new("updateMany(filter, update, options)", 2, 3, (name, call) => Update(name, many: true, call)),
            ["replaceOne"] = new("replaceOne(filter, document, options)", 2, 3, (name, call) => new MongoReplaceOne(name, call.Filter(), call.Replacement(1), call.Options(2))),
            // The filter is a must, as in mongosh: an empty one is written {}.
            ["deleteOne"] = new("deleteOne(filter)", 1, 1, (name, call) => new MongoDelete(name, Many: false, call.Filter())),
            ["deleteMany"] = new("deleteMany(filter)", 1, 1, (name, call) => new MongoDelete(name, Many: true, call.Filter())),
            ["findOneAndUpdate"] = new("findOneAndUpdate(filter, update, options)", 2, 3, FindOneAndUpdate),
            ["findOneAndReplace"] = new("findOneAndReplace(filter, document, options)", 2, 3, (name, call) => new MongoFindOneAndReplace(name, call.Filter(), call.Replacement(1), call.Options(2))),
            ["findOneAndDelete"] = new("findOneAndDelete(filter, options)", 1, 2, (name, call) => new MongoFindOneAndDelete(name, call.Filter(), call.Options(1))),
            ["createIndex"] = new("createIndex(keys, options)", 1, 2, (name, call) => new MongoCreateIndex(name, call.IndexKeys(0), call.Options(1))),
            ["dropIndex"] = new("dropIndex(\"name\")", 1, 1, DropIndex),
            ["drop"] = new("drop()", 0, 0, (name, _) => new MongoDropCollection(name)),
            ["renameCollection"] = new("renameCollection(\"new name\")", 1, 1, (name, call) => new MongoRenameCollection(name, call.CollectionName(0, "The new name")))
        };

        private static readonly Dictionary<string, Method> OfDatabase = new(StringComparer.Ordinal)
        {
            ["getCollectionNames"] = new("getCollectionNames()", 0, 0, (_, _) => new MongoGetCollectionNames()),
            ["getCollectionInfos"] = new("getCollectionInfos()", 0, 0, (_, _) => new MongoGetCollectionInfos()),
            ["stats"] = new("stats()", 0, 0, (_, _) => new MongoDatabaseStats()),
            ["createCollection"] = new("createCollection(\"name\", options)", 1, 2, (_, call) => new MongoCreateCollection(call.CollectionName(0, "The name of the collection"), call.Options(1))),
            ["createView"] = new("createView(\"name\", \"source\", [stages])", 3, 3, (_, call) => new MongoCreateView(call.CollectionName(0, "The name of the view"),
                call.CollectionName(1, "The collection a view reads"), call.Documents(2, "The stages of a view are")))
        };

        // What may follow find(…). The last ones are the end of a command: nothing can follow them.
        private static readonly Dictionary<string, Func<MongoFind, MongoCall, MongoCommand>> AfterFind = new(StringComparer.Ordinal)
        {
            ["sort"] = (find, call) => find with { Sort = call.Document(0, "The order") },
            ["limit"] = (find, call) => find with { Limit = call.Number() },
            ["skip"] = (find, call) => find with { Skip = call.Number() },
            ["projection"] = (find, call) => find with { Projection = call.Document(0, "The list of fields") },
            ["hint"] = (find, call) => find with { Hint = call.Index() },
            ["collation"] = (find, call) => find with { Collation = call.Document(0, "The collation") },
            ["maxTimeMS"] = (find, call) => find with { MaxTimeMs = call.Number() },
            ["pretty"] = (find, _) => find,
            ["count"] = Count,
            ["explain"] = (find, call) => find with { Explain = Verbosity(call) },
            ["toArray"] = (find, _) => find
        };

        private static readonly Dictionary<string, Func<MongoAggregate, MongoCall, MongoCommand>> AfterAggregate = new(StringComparer.Ordinal)
        {
            ["pretty"] = (aggregate, _) => aggregate,
            ["explain"] = (aggregate, call) => aggregate with { Explain = Verbosity(call) },
            ["toArray"] = (aggregate, _) => aggregate
        };

        // For the test that compares them with the editor's words (mongoWords.ts in the UI). getCollection isn't in the table: a command goes on after it.
        internal static IEnumerable<string> DatabaseMethods => OfDatabase.Keys.Append("getCollection");
        internal static IEnumerable<string> CollectionMethods => OfCollection.Keys;
        internal static IEnumerable<string> FindMethods => AfterFind.Keys;
        internal static IEnumerable<string> AggregateMethods => AfterAggregate.Keys;

        // For the assistant: each with its brackets.
        internal static IEnumerable<string> DatabaseUsages => OfDatabase.Values.Select(method => method.Usage);
        internal static IEnumerable<string> CollectionUsages => OfCollection.Values.Select(method => method.Usage);
        internal static IEnumerable<string> FindUsages => AfterFind.Keys.Select(UsageOfNext);
        internal static IEnumerable<string> AggregateUsages => AfterAggregate.Keys.Select(UsageOfNext);

        private static string UsageOfNext(string name) => HasNoArgument(name) ? $"{name}()" : UsageAfterFind(name);

        private static bool HasNoArgument(string name) => name is "pretty" or "count" or "toArray";

        private static readonly HashSet<string> EndsCommand = ["count", "explain", "toArray"];

        private readonly MongoTokens _tokens;
        private readonly MongoValueReader _values;

        private MongoCommandReader(MongoTokens tokens)
        {
            _tokens = tokens;
            _values = new MongoValueReader(tokens);
        }

        // Throws MongoScriptException, and nothing else, for a statement that isn't a command.
        internal static MongoCommand Read(string script, MongoStatementPlace place) => new MongoCommandReader(new MongoTokens(script, place)).Read();

        // The server's rule (mongosh has the same one): tried on MongoDB 8.0.
        internal static bool IsCollectionName(string name) => name.Length > 0 && !name.Contains('$') && !name.Contains('\0');

        private MongoCommand Read()
        {
            ReadDb();
            // The parts of the collection's name: db.system.profile is one collection.
            var parts = new List<(string Name, int Offset)>();
            string? collection = null;
            while (true)
            {
                if (_tokens.Current.Is('('))
                {
                    if (parts.Count == 0)
                    {
                        throw _tokens.Unexpected(PlainNameExpected);
                    }
                    var (method, offset) = parts[^1];
                    if (collection is null && parts.Count == 1 && method == "getCollection")
                    {
                        collection = Call(method, "getCollection(\"name\")", 1, 1, offset).CollectionName(0, "The name of the collection");
                        parts.Clear();
                        continue;
                    }
                    parts.RemoveAt(parts.Count - 1);
                    var command = collection is null && parts.Count == 0 ? ReadDatabaseMethod(method, offset)
                        : ReadCollectionMethod(NameOf(collection, parts), method, offset);
                    return _tokens.Current.Kind == MongoTokenKind.End ? command : throw _tokens.Unexpected(EndExpected);
                }
                if (_tokens.TakeIf('.'))
                {
                    parts.Add((_tokens.Text(_tokens.Current.Kind == MongoTokenKind.Name ? _tokens.Current : throw _tokens.Unexpected(PlainNameExpected)), _tokens.Current.Start));
                    _tokens.Take();
                }
                else if (_tokens.Current.Is('['))
                {
                    parts.Add(ReadBracketed());
                }
                else
                {
                    throw NotACall(collection is not null, parts);
                }
            }
        }

        private void ReadDb()
        {
            var first = _tokens.Current;
            if (first.Kind == MongoTokenKind.Name && _tokens.Text(first) is var word && word != "db")
            {
                var answer = word.Equals("db", StringComparison.OrdinalIgnoreCase) ? new MongoMissing.Answer("It is written db, in small letters.") : MongoMissing.Start(word);
                throw new MongoScriptException(answer.Text, first.Start, answer.IsRefusal);
            }
            if (first.Kind != MongoTokenKind.Name)
            {
                // A comment or a text that doesn't end says so itself.
                throw first.Kind is MongoTokenKind.UnclosedComment or MongoTokenKind.UnclosedText ? _tokens.Unexpected("") : new MongoScriptException(MongoMissing.NoShell, first.Start);
            }
            _tokens.Take();
        }

        // db["my-films"], as in JavaScript.
        private (string Name, int Offset) ReadBracketed()
        {
            _tokens.Open();
            var token = _tokens.Current;
            if (token.Kind != MongoTokenKind.Text)
            {
                throw _tokens.Unexpected("The name of a collection in quotes is missing here, as in db[\"my-films\"].");
            }
            _tokens.Take();
            _tokens.Close(']', afterValue: false);
            return (MongoTexts.Read(_tokens.Span(token), token.Start), token.Start);
        }

        // The path ended without a call.
        private MongoScriptException NotACall(bool hasCollection, List<(string Name, int Offset)> parts)
        {
            var hasName = hasCollection || parts.Count > 0;
            // db.films.find, or db.stats.
            if (parts.Count > 0 && _tokens.Current.Kind == MongoTokenKind.End
                && (hasCollection || parts.Count > 1 ? OfCollection : OfDatabase).TryGetValue(parts[^1].Name, out var method))
            {
                return new MongoScriptException($"{parts[^1].Name} needs brackets: {method.Usage}.", parts[^1].Offset);
            }
            // db.runCommand: the same as with brackets, but nobody has tried anything yet, so it isn't counted.
            if (parts.Count > 0 && _tokens.Current.Kind == MongoTokenKind.End
                && (hasCollection || parts.Count > 1 ? MongoMissing.OfCollection(parts[^1].Name) : MongoMissing.OfDatabase(parts[^1].Name)) is { } missing)
            {
                return new MongoScriptException(missing.Text, parts[^1].Offset);
            }
            // db.2006films: the lexer sees a number that begins with a dot. db.my-films: a minus.
            if (_tokens.Current.Kind == MongoTokenKind.Number || (hasName && _tokens.Current.Is('-')))
            {
                return new MongoScriptException(PlainNameExpected, _tokens.Current.Start);
            }
            return _tokens.Current.Kind == MongoTokenKind.End ? new MongoScriptException(hasName ? OnlyCollection : NoCommand, _tokens.Current.Start)
                : _tokens.Current.Is('=') ? new MongoScriptException(MongoMissing.NoShell, _tokens.Current.Start)
                : _tokens.Unexpected(hasName ? OnlyCollection : NoCommand);
        }

        private static string NameOf(string? collection, List<(string Name, int Offset)> parts)
        {
            var name = string.Join('.', parts.Select(part => part.Name).Prepend(collection).Where(part => part is not null));
            return IsCollectionName(name) ? name : throw new MongoScriptException(BadCollectionName, parts[0].Offset);
        }

        private MongoCall Call(string method, string usage, int min, int max, int offset) => new(method, usage, min, max, offset, _values.ReadArguments());

        private MongoCommand ReadDatabaseMethod(string name, int offset)
        {
            if (OfDatabase.TryGetValue(name, out var method))
            {
                return method.Read("", Call(name, method.Usage, method.Min, method.Max, offset));
            }
            if (MongoMissing.OfDatabase(name) is { } answer)
            {
                throw new MongoScriptException(answer.Text, offset, answer.IsRefusal);
            }
            throw new MongoScriptException(OfCollection.ContainsKey(name) || MongoMissing.OfCollection(name) is not null
                ? $"{name} needs a collection: db.films.{name}(…)."
                : NoMethod(name, "The database", OfDatabase.Keys), offset);
        }

        private MongoCommand ReadCollectionMethod(string collection, string name, int offset)
        {
            if (!OfCollection.TryGetValue(name, out var method))
            {
                var answer = MongoMissing.OfCollection(name);
                throw new MongoScriptException(answer?.Text ?? NoMethod(name, "A collection", OfCollection.Keys), offset, answer?.IsRefusal ?? false);
            }
            var command = method.Read(collection, Call(name, method.Usage, method.Min, method.Max, offset));
            return command switch
            {
                // Not after findOne, whose result is a document in mongosh.
                MongoFind find when name == "find" => ReadWhatFollows(find, AfterFind, name),
                MongoAggregate aggregate => ReadWhatFollows(aggregate, AfterAggregate, name),
                _ => _tokens.Current.Is('.') ? throw NothingFollows(name, method) : command
            };
        }

        private MongoScriptException NothingFollows(string name, Method method)
        {
            var dot = _tokens.Take();
            return new MongoScriptException(_tokens.Current.Kind == MongoTokenKind.Name && _tokens.Text(_tokens.Current) == "explain"
                ? MongoMissing.Explain(name, method.Usage.Contains("(filter", StringComparison.Ordinal)) : $"Nothing can follow {name}(…).", dot.Start);
        }

        private MongoCommand ReadWhatFollows<T>(T command, Dictionary<string, Func<T, MongoCall, MongoCommand>> known, string first) where T : MongoCommand
        {
            while (_tokens.TakeIf('.'))
            {
                var token = _tokens.Current;
                var name = token.Kind == MongoTokenKind.Name ? _tokens.Text(token) : throw _tokens.Unexpected($"A name is missing here. After {first}(…) there can be: {string.Join(", ", known.Keys)}.");
                if (!known.TryGetValue(name, out var apply))
                {
                    throw new MongoScriptException(MongoMissing.OfResult(name) ?? (AfterFind.ContainsKey(name) ? MongoMissing.OfPipeline(name) : NoMethod(name, $"The result of {first}", known.Keys)), token.Start);
                }
                _tokens.Take();
                if (!_tokens.Current.Is('('))
                {
                    throw _tokens.Unexpected($"{name} needs brackets: {name}(…).");
                }
                var hasNoArgument = HasNoArgument(name);
                var result = apply(command, Call(name, UsageOfNext(name), hasNoArgument || name == "explain" ? 0 : 1, hasNoArgument ? 0 : 1, token.Start));
                if (EndsCommand.Contains(name))
                {
                    return _tokens.Current.Is('.') ? throw new MongoScriptException($"Nothing can follow {name}(…).", _tokens.Current.Start) : result;
                }
                command = (T)result;
            }
            return command;
        }

        private static string UsageAfterFind(string name) => name switch
        {
            "sort" => "sort({ year: 1 })",
            "limit" or "skip" => $"{name}(10)",
            "projection" => "projection({ title: 1 })",
            "hint" => "hint(\"name of an index\")",
            "collation" => "collation({ locale: \"en\" })",
            "maxTimeMS" => "maxTimeMS(1000)",
            _ => "explain(\"executionStats\")"
        };

        private static string NoMethod(string name, string owner, IEnumerable<string> known)
            => $"{owner} has no method {MongoWords.Quoted(name)} here." + (MongoWords.Nearest(name, known) is { } near ? $" Did you mean {near}?" : $" There are: {string.Join(", ", known)}.");

        private static MongoFind Find(string collection, MongoCall call)
            => new(collection, call.Filter()) { Projection = call.Count > 1 ? call.Document(1, "The list of fields") : null };

        // Two forms, as in mongosh: the pipeline as a list, and maybe options; or the stages as arguments of their own.
        private static MongoAggregate Aggregate(string collection, MongoCall call)
        {
            if (call.Count == 0 || call.Value(0) is not BsonArray)
            {
                return new MongoAggregate(collection, Ending(call.AllDocuments("A stage"), call.Offset), []);
            }
            return call.Count <= 2 ? new MongoAggregate(collection, Ending(call.Documents(0, "The stages of aggregate are"), stage => call.Offset(0, stage)), call.Options(1))
                : throw call.Wrong(2, "That is more than aggregate takes: aggregate([stages], options).");
        }

        // Wherever the stage is: the server takes it only as the first one, and says so itself, but that would take a second try.
        private static IReadOnlyList<BsonDocument> Ending(IReadOnlyList<BsonDocument> stages, Func<int, int> offsetOf)
        {
            for (var i = 0; i < stages.Count; i++)
            {
                if (stages[i].Contains("$changeStream"))
                {
                    throw new MongoScriptException(MongoMissing.NoChangeStream, offsetOf(i));
                }
            }
            return stages;
        }

        private static MongoUpdate Update(string collection, bool many, MongoCall call)
        {
            var options = call.Options(2);
            return new(collection, many, call.Filter(), call.Update(1, options), options);
        }

        private static MongoFindOneAndUpdate FindOneAndUpdate(string collection, MongoCall call)
        {
            var options = call.Options(2);
            return new(collection, call.Filter(), call.Update(1, options), options);
        }

        private static MongoInsertMany InsertMany(string collection, MongoCall call)
        {
            var documents = call.Documents(0, "insertMany takes a list of documents");
            return documents.Count > 0 ? new MongoInsertMany(collection, documents, call.Options(1).GetValue("ordered", true).AsBoolean)
                : throw call.Wrong(0, "There is no document in this list.");
        }

        private static MongoDropIndex DropIndex(string collection, MongoCall call)
            => call.IsText(0) && call.Value(0) == "*" ? throw call.Wrong(0, "Only one index at a time is dropped here: write its name.") : new MongoDropIndex(collection, call.Index());

        // With nothing that needs the documents, the server's own notes will do, as in mongosh.
        private static MongoCommand Count(MongoFind find, MongoCall call)
            => find is { Filter.ElementCount: 0, Limit: null, Skip: null, Hint: null, Collation: null } ? new MongoEstimatedCount(find.Collection) { MaxTimeMs = find.MaxTimeMs }
                : Counting(new(find.Collection, find.Filter) { Limit = find.Limit, Skip = find.Skip, Hint = find.Hint, Collation = find.Collation, MaxTimeMs = find.MaxTimeMs }, call);

        // A count is sent as a pipeline, and MongoCommands sends none with these names in it, wherever they are. No server knows them in a
        // filter either, so this is a mistake in the text and no attempt to write.
        private static MongoCount Counting(MongoCount count, MongoCall call)
            => MongoReading.HasOutput(count.Filter) ? throw call.Wrong(NoOutputInFilter) : count;

        private static string Verbosity(MongoCall call)
        {
            const string Known = "explain takes \"queryPlanner\" (the default), \"executionStats\" or \"allPlansExecution\". The last two run the command.";
            return call.Count == 0 ? "queryPlanner"
                : call.IsText(0) && call.Value(0).AsString is "queryPlanner" or "executionStats" or "allPlansExecution" ? call.Value(0).AsString
                : throw call.Wrong(0, Known);
        }
    }
}

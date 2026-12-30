using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using MongoDB.Bson;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.MongoDb
{
    // Scripts for the tree's menu, in mongosh's language as the reader of commands takes it. Without a ";" at the end, as people write
    // there. Definitions come from the server's own description of a collection, a view or an index; MongoTreeScript finds out whether they
    // can run here. All that is made of such a description is made inside MongoErrors.Run: a server can send anything.
    // The schema of a request is always the database (MongoSchemaReader): any other is refused.
    internal sealed class MongoScriptGenerator : ICollectionScriptGenerator
    {
        internal const string NoViews = "FerretDB has no views.";
        internal const string IdIndex = "This is the index on _id. The server makes it with every collection, and it can't be dropped.";
        internal const string NoRightToSeeOptions = "You may not see the options of this collection, so they are missing here.";
        internal const string NoRightToSeeIndexes = "You may not see the indexes of this collection, so they are missing here.";
        internal const string NoRightToSeeView = "You may not see how this view is made.";
        internal const string NoRightToSeeIndex = "You may not see the indexes of this collection.";

        // More than anyone fills in by hand.
        internal const int MaxFields = 100;

        // What the server adds to an index by itself.
        private static readonly HashSet<string> OwnOfServer = ["v", "key", "name", "ns", "background", "textIndexVersion", "2dsphereIndexVersion"];

        private readonly string _database;
        private readonly MongoSchemaReader _schema;
        private readonly bool _isFerretDb;

        public MongoScriptGenerator(string database, MongoSchemaReader schema, bool isFerretDb)
        {
            _database = database;
            _schema = schema;
            _isFerretDb = isFerretDb;
        }

        // Without a number, all of them: the server's row limit is what ends the result.
        public string GetTopNTableRecordsScript(string schema, string table, int? recordsNumber)
            => Template($"{Collection(schema, table)}.find({{}}){(recordsNumber is > 0 ? string.Create(CultureInfo.InvariantCulture, $".limit({recordsNumber})") : "")}");

        public string GetCountDocumentsScript(string schema, string collection) => Template($"{Collection(schema, collection)}.countDocuments({{}})");

        public string GetCreateNewTableScript(string schema)
        {
            CheckSchema(schema);
            return Template("db.createCollection(\"my_collection\")");
        }

        public string GetDropTableScript(string schema, string table) => Template($"{Collection(schema, table)}.drop()");

        public string GetRenameCollectionScript(string schema, string collection)
            => Template($"{Collection(schema, collection)}.renameCollection({MongoLiterals.Text($"{collection}_new")})");

        public string GetCreateNewIndexScript(string schema, string collection)
            => new MongoTreeScript().Comment("1 is ascending, -1 is descending.").Template($"{Collection(schema, collection)}.createIndex({{ field: 1 }}, {{ unique: false }})").ToString();

        public string GetDropIndexScript(string schema, string collection, string index)
        {
            var name = Collection(schema, collection);
            return index == "_id_" ? new MongoTreeScript().Comment(IdIndex).ToString() : Template($"{name}.dropIndex({MongoLiterals.Text(index)})");
        }

        public string GetCreateViewScript(string schema)
        {
            CheckSchema(schema);
            return _isFerretDb ? new MongoTreeScript().Comment(NoViews).ToString()
                : Template("""
                    db.createView("my_view", "my_collection", [
                      { $match: { field: "value" } },
                      { $project: { field: 1 } }
                    ])
                    """.ReplaceLineEndings("\n"));
        }

        public string GetDropViewScript(string schema, string name) => Template($"{Collection(schema, name)}.drop()");

        // The collection, then its indexes. What else it was made with (capped, a validator, a time series) createCollection doesn't take here;
        // the script says so, or its reader would believe that the copy is the same.
        public Task<string> GetCreateTableScript(string schema, string table, CancellationToken ct = default)
        {
            var name = Collection(schema, table);
            return MongoErrors.Run(async () =>
            {
                var collection = await _schema.DescribeAsync(table, ct);
                if (collection.IsView)
                {
                    throw MongoSchemaReader.NotFound(table);
                }
                var script = new MongoTreeScript();
                if (collection.Options is null)
                {
                    script.Comment(NoRightToSeeOptions);
                }
                var collation = collection.Options?.GetValue("collation", null) as BsonDocument;
                AddLeftOut(script, "createCollection", (collection.Options ?? []).Names.Where(option => option != "collation"));
                script.Command("db.createCollection", collation is null ? [table] : [table, new BsonDocument("collation", WithoutVersion(collation))]);
                if (collection.Indexes is null)
                {
                    script.Comment(NoRightToSeeIndexes);
                }
                // A clustered index is one of the options above.
                foreach (var index in (collection.Indexes ?? []).Where(index => index["name"] != "_id_" && !index.Contains("clustered")))
                {
                    AddIndex(script, name, index, collation is not null);
                }
                return script.ToString();
            });
        }

        public Task<string> GetIndexDefinition(string schema, string collection, string index, CancellationToken ct = default)
        {
            var name = Collection(schema, collection);
            return MongoErrors.Run(async () =>
            {
                var description = await _schema.DescribeAsync(collection, ct);
                var script = new MongoTreeScript();
                if (description.Indexes is null && !description.IsView)
                {
                    return script.Comment(NoRightToSeeIndex).ToString();
                }
                var shown = new Dictionary<string, int>(StringComparer.Ordinal);
                var found = (description.Indexes ?? []).FirstOrDefault(one => MongoText.Name(one["name"].AsString, shown) == index)
                    ?? throw new DatabaseObjectNotFoundException($"The collection {collection} has no index {index}.");
                if (index == "_id_")
                {
                    script.Comment(IdIndex);
                }
                else
                {
                    AddIndex(script, name, found, description.Options?.Contains("collation") ?? false);
                }
                return script.ToString();
            });
        }

        // MongoDB can't replace a view, so the drop is there too, as a comment.
        public Task<string> GetViewDefinition(string schema, string name, CancellationToken ct = default)
        {
            var start = Collection(schema, name);
            return MongoErrors.Run(async () =>
            {
                var view = await _schema.DescribeAsync(name, ct);
                if (!view.IsView)
                {
                    throw new DatabaseObjectNotFoundException($"The view {name} doesn't exist, or you may not read it.");
                }
                var script = new MongoTreeScript();
                if (view.Options is not { } options || !options.Contains("viewOn"))
                {
                    return script.Comment(NoRightToSeeView).ToString();
                }
                script.Comment("To change this view, drop it first:").CommentedCommand($"{start}.drop");
                AddLeftOut(script, "createView", options.Names.Where(option => option is not ("viewOn" or "pipeline")));
                return script.Command("db.createView", name, options["viewOn"], options.GetValue("pipeline", new BsonArray())).ToString();
            });
        }

        // For Convert to…: the createView command alone, whether or not it could run here.
        internal Task<ObjectSource> ReadViewSource(string schema, string name, CancellationToken ct)
        {
            Collection(schema, name);
            return MongoErrors.Run(async () =>
            {
                var view = await _schema.DescribeAsync(name, ct);
                if (!view.IsView)
                {
                    throw new DatabaseObjectNotFoundException($"The view {name} doesn't exist, or you may not read it.");
                }
                return view.Options is not { } options || !options.Contains("viewOn")
                    ? ObjectSource.NotRead($"You may not see how the view {name} is made.")
                    : ObjectSource.Of(MongoTreeScript.Call("db.createView", [name, options["viewOn"], options.GetValue("pipeline", new BsonArray())]));
            });
        }

        // Every field of a sample, with an empty value of its type.
        public Task<string> GetInsertTableScript(string schema, string table, CancellationToken ct = default)
        {
            var name = Collection(schema, table);
            return MongoErrors.Run(async () =>
            {
                var fields = await _schema.SampledFieldsAsync(table, ct);
                var script = new MongoTreeScript();
                if (fields.Count == 0)
                {
                    return script.Comment("This collection is empty, so there are no fields to show.").Template($"{name}.insertOne({{ field: \"value\" }})").ToString();
                }
                var isIdMade = fields[0] is { Name: "_id", Type: "objectId" };
                if (isIdMade)
                {
                    script.Comment("Without an _id the document gets a new ObjectId.");
                }
                var given = fields.Skip(isIdMade ? 1 : 0).ToList();
                if (given.Count > MaxFields)
                {
                    script.Comment(string.Create(CultureInfo.InvariantCulture, $"Only the first {MaxFields} fields are here."));
                }
                return script.Template($"{name}.insertOne({Fields(given.Take(MaxFields).ToList())})").ToString();
            });
        }

        // MongoDB has neither procedures nor functions of the user's that could run here, and the tree has no folder for them.
        public string GetCreateStoredProcedureScript(string schema) => throw NotAvailable();
        public string GetCreateFunctionScript(string schema) => throw NotAvailable();
        public Task<string> GetProcedureDefinition(string schema, string name, CancellationToken ct = default) => throw NotAvailable();
        public Task<string> GetDropProcedureScript(string schema, string name, CancellationToken ct = default) => throw NotAvailable();

        private static FeatureNotAvailableException NotAvailable() => new(ServerType.MongoDB, DatabaseFeature.Scripts);

        private static string Template(string command) => new MongoTreeScript().Template(command).ToString();

        private static string Fields(List<MongoFields.Field> fields)
        {
            if (fields.Count == 0)
            {
                return "{}";
            }
            var text = new StringBuilder("{\n");
            // The names of a sample together can be longer than a script.
            for (var i = 0; i < fields.Count && text.Length <= MongoScriptLimits.MaxScriptLength; i++)
            {
                var (literal, note) = Sample(fields[i]);
                text.Append("  ").Append(MongoLiterals.Key(fields[i].Name)).Append(": ").Append(literal).Append(i < fields.Count - 1 ? "," : "").Append(note is null ? "" : $" // {note}").Append('\n');
            }
            return text.Append('}').ToString();
        }

        // Note: for a type that has no literal here, or for a field with several. MongoDB's names of the types are MongoFields.TypeName's.
        private static (string Literal, string? Note) Sample(MongoFields.Field field)
        {
            var literal = field.Type switch
            {
                "string" => "\"\"",
                "int" => "0",
                "long" => "NumberLong(\"0\")",
                "double" => "Double(0)",
                "decimal" => "NumberDecimal(\"0\")",
                "bool" => "false",
                "date" => "ISODate(\"2026-01-01T00:00:00Z\")",
                "objectId" => "ObjectId(\"000000000000000000000000\")",
                "document" => "{}",
                "array" => "[]",
                "binData" => "BinData(0, \"\")",
                "regex" => "/a/",
                "timestamp" => "Timestamp(0, 0)",
                "minKey" => "MinKey()",
                "maxKey" => "MaxKey()",
                _ => null
            };
            return (literal ?? "null", field.Name == "_id" ? "a value of its own for every document"
                : literal is null && field.Type != MongoFields.Null ? field.Type : null);
        }

        private static void AddIndex(MongoTreeScript script, string collection, BsonDocument index, bool hasCollation)
        {
            var keys = new BsonDocument(true);
            var weights = index.GetValue("weights", new BsonDocument()).AsBsonDocument;
            foreach (var key in index["key"].AsBsonDocument)
            {
                // The key of a text index is the server's own (_fts, _ftsx); its fields are in the weights.
                if (key.Name == "_fts")
                {
                    keys.AddRange(weights.Names.Select(field => new BsonElement(field, "text")));
                }
                else if (key.Name != "_ftsx")
                {
                    // 1, whatever number a driver has sent for it.
                    keys.Add(key.Name, MongoNumbers.AsLong(key.Value) is >= int.MinValue and <= int.MaxValue and var number ? (int)number : key.Value);
                }
            }

            var options = new BsonDocument();
            var leftOut = new List<string>();
            if (index["name"].AsString is var name && name != MongoWriteCommand.NameOf(keys))
            {
                options["name"] = name;
            }
            foreach (var option in index.Where(option => !OwnOfServer.Contains(option.Name) && !IsDefault(option)))
            {
                if (MongoOptions.FromServer("createIndex", option.Name, option.Value) is { } value)
                {
                    options[option.Name] = option.Name == "collation" && value is BsonDocument collation ? WithoutVersion(collation) : value;
                }
                else
                {
                    leftOut.Add(option.Name);
                }
            }
            // Without one of its own an index gets the collection's.
            if (hasCollation && !index.Contains("collation"))
            {
                options["collation"] = new BsonDocument("locale", "simple");
            }

            AddLeftOut(script, "createIndex", leftOut);
            script.Command($"{collection}.createIndex", options.ElementCount == 0 ? [keys] : [keys, options]);
        }

        // What a text index has when nobody said anything.
        private static bool IsDefault(BsonElement option) => option.Name switch
        {
            "weights" => option.Value is BsonDocument weights && weights.Values.All(weight => weight.IsNumeric && weight == 1),
            "default_language" => option.Value == "english",
            "language_override" => option.Value == "language",
            _ => false
        };

        // The version of the server's own library: another server refuses it.
        private static BsonDocument WithoutVersion(BsonDocument collation) => new(collation.Where(part => part.Name != "version"));

        private static void AddLeftOut(MongoTreeScript script, string method, IEnumerable<string> options)
        {
            var names = options.Select(option => MongoText.Shorten(option, 40)).ToList();
            if (names.Count > 0)
            {
                script.Comment($"Not in this script, because {method} can't set it here: {string.Join(", ", names)}.");
            }
        }

        // The beginning of a command: db.films.
        private string Collection(string schema, string name)
        {
            CheckSchema(schema);
            return MongoCommandReader.IsCollectionName(name) ? MongoNames.Collection(name) : throw new ArgumentException(MongoCommandReader.BadCollectionName);
        }

        internal void CheckSchema(string schema)
        {
            if (schema != _database)
            {
                throw new ArgumentException("For MongoDB the schema is the database: the two must be the same.");
            }
        }
    }
}

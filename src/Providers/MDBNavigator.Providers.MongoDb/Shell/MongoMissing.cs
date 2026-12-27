namespace MDBNavigator.Providers.MongoDb
{
    // What people know from mongosh, or from another shell, and don't find here: what to do instead.
    internal static class MongoMissing
    {
        // IsRefusal: see MongoScriptException.
        internal sealed record Answer(string Text, bool IsRefusal = false);

        internal const string NoShell = "Only commands that begin with \"db.\" are read, such as db.films.find({ year: 2006 }). Variables, loops, functions and everything else that is JavaScript aren't run here.";
        private const string NoSql = "This isn't a command of MongoDB, which doesn't read SQL. A query is written db.films.find({ year: 2006 }).";
        private const string NoShow = "\"show\" isn't there. The tree shows the databases and collections, and db.getCollectionNames() lists the collections.";
        private const string NoCursor = "The whole result is shown, up to this server's row limit, so there is nothing to step through. ";
        private const string NoWatch = "watch isn't there: a command here ends with its result.";
        // The stage behind watch. It would wait for a change until the time is up, and block everything after it.
        internal const string NoChangeStream = "$changeStream isn't there: it waits for changes and never ends, and a command here ends with its result.";
        private const string NoAdministration = "The server, its users and its settings aren't managed here.";
        private const string NoReplicaSet = "Replica sets and sharded clusters aren't managed here.";

        // The first word of a statement.
        private static readonly Dictionary<string, Answer> Starts = new(StringComparer.Ordinal)
        {
            ["use"] = new("\"use\" isn't there. Choose the database above the editor; db always means that one."),
            ["show"] = new(NoShow),
            ["it"] = new(NoCursor + "\"it\" isn't there."),
            ["rs"] = new(NoReplicaSet, IsRefusal: true),
            ["sh"] = new(NoReplicaSet, IsRefusal: true)
        };

        private static readonly HashSet<string> Sql = new(StringComparer.OrdinalIgnoreCase) { "select", "insert", "update", "delete", "create", "drop", "alter", "with", "explain" };

        // After a collection: db.films.<name>(…).
        private static readonly Dictionary<string, Answer> OfCollections = new(StringComparer.Ordinal)
        {
            ["insert"] = new("insert is no longer there. Use insertOne for one document, insertMany for several."),
            ["update"] = new("update is no longer there. Use updateOne or updateMany."),
            ["remove"] = new("remove is no longer there. Use deleteOne or deleteMany."),
            ["save"] = new("save is no longer there. Use insertOne, or replaceOne with { upsert: true }."),
            ["findAll"] = new("There is no findAll. Use find()."),
            ["findAndModify"] = new("findAndModify isn't there. Use findOneAndUpdate, findOneAndReplace or findOneAndDelete."),
            ["ensureIndex"] = new("ensureIndex is no longer there. Use createIndex."),
            ["createIndexes"] = new("createIndexes isn't there. Use createIndex once for each index."),
            ["dropIndexes"] = new("dropIndexes isn't there. Use dropIndex with the name of one index."),
            ["bulkWrite"] = new("bulkWrite isn't there. Write its operations as commands of their own, with a \";\" between them."),
            ["explain"] = new("Write explain at the end: db.films.find({ year: 2006 }).explain()."),
            ["watch"] = new(NoWatch),
            ["stats"] = new("stats isn't there for a collection. db.stats() is about the whole database, and the $collStats stage of aggregate about one collection."),
            ["mapReduce"] = new("mapReduce" + MongoValueReader.ServerSideJavaScript, IsRefusal: true),
            ["group"] = new("group is no longer there. Use aggregate with the $group stage.")
        };

        // After db: db.<name>(…).
        private static readonly Dictionary<string, Answer> OfDatabases = new(StringComparer.Ordinal)
        {
            ["runCommand"] = new("runCommand isn't available here. Use the methods of the collections and of the database.", IsRefusal: true),
            ["adminCommand"] = new("adminCommand isn't available here. " + NoAdministration, IsRefusal: true),
            ["getSiblingDB"] = new("getSiblingDB isn't available here. Choose the database above the editor; db always means that one.", IsRefusal: true),
            ["getMongo"] = new("getMongo isn't available here. " + NoAdministration, IsRefusal: true),
            ["dropDatabase"] = new("dropDatabase isn't available here. A collection is dropped with db.films.drop().", IsRefusal: true),
            ["eval"] = new("eval" + MongoValueReader.ServerSideJavaScript, IsRefusal: true),
            ["aggregate"] = new("aggregate needs a collection here: db.films.aggregate([…])."),
            ["watch"] = new(NoWatch),
            ["printCollectionStats"] = new("printCollectionStats isn't there. db.stats() is about the whole database.")
        };

        private static readonly HashSet<string> Administration = new(StringComparer.Ordinal)
        {
            "auth", "changeUserPassword", "createRole", "createUser", "currentOp", "disableFreeMonitoring", "dropAllRoles", "dropAllUsers", "dropRole", "dropUser",
            "enableFreeMonitoring", "fsyncLock", "fsyncUnlock", "getProfilingStatus", "getRole", "getRoles", "getUser", "getUsers", "grantPrivilegesToRole",
            "grantRolesToRole", "grantRolesToUser", "killOp", "logout", "revokePrivilegesFromRole", "revokeRolesFromRole", "revokeRolesFromUser", "rotateCertificates",
            "serverCmdLineOpts", "setLogLevel", "setProfilingLevel", "shutdownServer", "updateRole", "updateUser"
        };

        // After find(…) or aggregate(…).
        private static readonly Dictionary<string, string> OfResults = new(StringComparer.Ordinal)
        {
            ["forEach"] = "forEach takes a function, which isn't run here. The documents are in the result.",
            ["map"] = "map takes a function, which isn't run here. A projection, or $project in a pipeline, chooses and calculates fields.",
            ["next"] = NoCursor + "For one document, use findOne() or limit(1).",
            ["hasNext"] = NoCursor + "For one document, use findOne() or limit(1).",
            ["size"] = "size isn't there. Use count().",
            ["itcount"] = "itcount isn't there. Use count().",
            ["length"] = "length isn't there. Use count().",
            ["batchSize"] = "batchSize isn't there: the app reads the result in batches of its own.",
            ["project"] = "project isn't there. Use projection({ title: 1 }).",
            ["readPref"] = "readPref isn't there. " + NoReplicaSet,
            ["tailable"] = "tailable isn't there: a command here ends with its result."
        };

        internal static Answer Start(string word)
            => Starts.GetValueOrDefault(word) ?? (Sql.Contains(word) ? new Answer(NoSql) : new Answer(NoShell));

        internal static Answer? OfCollection(string method) => OfCollections.GetValueOrDefault(method);

        internal static Answer? OfDatabase(string method)
            => OfDatabases.GetValueOrDefault(method)
                ?? (Administration.Contains(method) ? new Answer($"{method} isn't available here. {NoAdministration}", IsRefusal: true) : null);

        internal static string? OfResult(string method) => OfResults.GetValueOrDefault(method);

        // explain, after a command that can't be explained here.
        internal static string Explain(string method, bool hasFilter) => $"explain can only follow find and aggregate, not {method}."
            + (hasFilter ? " To see how the documents are found, explain a find with the same filter: db.films.find({ year: 2006 }).explain()." : "");

        // What can follow find, after aggregate.
        internal static string OfPipeline(string method) => method switch
        {
            "sort" => "sort can only follow find. In a pipeline it is a stage: { $sort: { year: 1 } }.",
            "limit" or "skip" => $"{method} can only follow find. In a pipeline it is a stage: {{ ${method}: 10 }}.",
            "projection" => "projection can only follow find. In a pipeline it is a stage: { $project: { title: 1 } }.",
            "count" => "count can only follow find. In a pipeline it is a stage: { $count: \"films\" }.",
            _ => $"{method} can only follow find. For a pipeline it is an option: aggregate([…], {{ {method}: … }})."
        };
    }
}

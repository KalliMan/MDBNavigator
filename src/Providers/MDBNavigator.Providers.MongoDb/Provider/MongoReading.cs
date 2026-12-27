using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // The commands that change nothing in a server. A list of those that may be sent, not of those that may not: a new one is refused until
    // somebody has thought about it.
    internal static class MongoReading
    {
        // explain is looked into, and aggregate too (HasOutput).
        private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
        {
            "aggregate", "buildInfo", "count", "dbStats", "distinct", "explain", "find", "getMore", "killCursors", "listCollections", "listDatabases", "listIndexes", "ping"
        };

        internal static bool Is(BsonDocument command)
        {
            var (name, value) = (command.GetElement(0).Name, command[0]);
            return Names.Contains(name) && !HasOutput(command.GetValue("pipeline", BsonNull.Value))
                && (name != "explain" || (value is BsonDocument { ElementCount: > 0 } explained && explained.GetElement(0).Name != "explain" && Is(explained)));
        }

        // $out and $merge write the result of a pipeline into a collection. Looked for at every depth, although the servers take them only
        // as the last stage: it is better to refuse too much than to find out what another server allows.
        internal static bool HasOutput(BsonValue value) => value switch
        {
            BsonDocument document => document.Any(element => element.Name is "$out" or "$merge" || HasOutput(element.Value)),
            BsonArray array => array.Any(HasOutput),
            _ => false
        };
    }
}

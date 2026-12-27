namespace MDBNavigator.Providers.MongoDb
{
    // What helps with an error of the server's, where its own words don't: because the app or the server's set-up is the reason, or because
    // the name that was meant is known. Every other error keeps the server's words alone.
    // By the server's number and, where one number stands for many things (2 is every bad value), by its words: both servers', as MongoDB
    // 8.0 and FerretDB 2.7 say them. Words that a later version changes cost the hint and nothing else.
    internal static class MongoErrorHints
    {
        internal const string NotPrimary = "Only the primary of a replica set takes changes, and this server isn't it, or isn't it any more. "
            + "The app never goes on to another server by itself: connect to the primary.";

        internal const string NoReplicaSetYet = "This server belongs to a replica set that has no primary: the set is still starting, or was never set up (rs.initiate() in mongosh does that).";

        // MongoDuplicates adds the command that lists them.
        internal const string DuplicatesInTheWay = "The index wasn't made, because several documents have the same value already.";

        internal const string DuplicateInFerretDb = "A document with the same value is there already, and an index allows each value only once. FerretDB doesn't say here which index; db.films.getIndexes() lists them.";

        internal const string SortMemory = "On a large result this needs the server's disk: aggregate([…], { allowDiskUse: true }). An index on the field that is sorted by, or fewer documents, helps too.";

        internal const string StageMemory = "Give this stage less to do: put $match in front of it, and leave out fields that it doesn't need ($project).";

        internal const string TooLarge = "A document can't have more than 16 MB, and that is also true for one that a pipeline makes.";

        internal const string CursorGone = "The server forgets a result that nobody reads on for 10 minutes. Run the command again.";

        internal const string NoSuchCollection = "Capital and small letters count in the name of a collection. db.getCollectionNames() lists them.";

        internal const string NewNameTaken = "Nothing is replaced: drop the other collection first, or take another name.";

        internal const string NoTextIndex = "This makes one: db.films.createIndex({ title: \"text\" }).";

        internal const string NoPlaceIndex = "It needs an index of its own kind: db.films.createIndex({ place: \"2dsphere\" }).";

        internal const string NotFirstPlaceStage = "$geoNear must be the first stage of the pipeline. What the documents have to fulfil goes into its own option query: { $geoNear: { …, query: { year: 2006 } } }.";

        internal const string NoSuchIndex = "db.films.getIndexes() lists the indexes.";

        internal const string NoCollation = "FerretDB has no collations: it compares and sorts texts by their bytes. Leave the collation out.";

        internal const string ValidatorHint = "The collection has rules for its documents. db.getCollectionInfos() shows them, as \"validator\".";

        internal const string NotOnThisServer = "MongoDB 8.0 has it, but this server doesn't: it is an older version, or not MongoDB.";

        private enum Place { Field, Filter, Stage, Expression, Accumulator, Window, Update }

        // What stands before the name in the servers' words.
        private static readonly (string Words, Place Place)[] UnknownNames =
        [
            ("unknown operator: ", Place.Field),
            ("unknown top level operator: ", Place.Filter),
            ("Unrecognized pipeline stage name: ", Place.Stage),
            ("Unrecognized expression ", Place.Expression),
            ("Unknown expression ", Place.Expression),
            ("nknown group operator ", Place.Accumulator),
            ("Unrecognized window function, ", Place.Window),
            ("Unknown modifier: ", Place.Update)
        ];

        // message: the server's, as it came.
        internal static string? For(int code, string message)
        {
            return code switch
            {
                10107 or 10058 or 13435 or 189 or 11602 => NotPrimary,
                13436 => NoReplicaSetYet,
                11000 when message.StartsWith("Index build failed", StringComparison.Ordinal) => DuplicatesInTheWay,
                // FerretDB's PostgreSQL speaks in these two. 1 is "an internal error".
                1 when Has("could not create exclusion constraint") || Has("could not create unique index") => DuplicatesInTheWay,
                1 when Has("violates exclusion constraint") => DuplicateInFerretDb,
                121 => ValidatorHint,
                292 => SortMemory,
                146 => StageMemory,
                // A document, a text inside one, and the last one is FerretDB's, inside the answer of a write.
                10334 or 16493 or 17419 or 17420 or 285999133 => TooLarge,
                43 => CursorGone,
                MongoErrors.NamespaceNotFound => NoSuchCollection,
                48 when Has("target namespace exists") => NewNameTaken,
                27 when Has("$text") => NoTextIndex,
                27 when Has("$geoNear") => NoPlaceIndex,
                _ when Has("unable to find index for $geoNear") => NoPlaceIndex,
                2 when Has("hint provided does not correspond to an existing index") => NoSuchIndex,
                115 when Has("collation") => NoCollation,
                40603 => NotFirstPlaceStage,
                _ => ForUnknownName(message)
            };

            bool Has(string words) => message.Contains(words, StringComparison.OrdinalIgnoreCase);
        }

        // An error that a server finds before it begins, so nothing was changed. Not all of them: those a user really meets.
        internal static bool IsFoundBeforeWork(MongoDatabaseException error) => error.Code is MongoErrors.Unauthorized or 10107 or 10058 or 13435 or 13436
                or 72 or 73 or 168 or 15952 or 31325 or 40323 or 40324 or 40601 or 40603
            || error.Message.StartsWith("Unknown modifier: ", StringComparison.Ordinal);

        private static string? ForUnknownName(string message)
        {
            foreach (var (words, place) in UnknownNames)
            {
                if (message.IndexOf(words, StringComparison.Ordinal) is >= 0 and var at && NameAt(message, at + words.Length) is { } name)
                {
                    return ForName(name, place);
                }
            }
            return null;
        }

        // $match, with or without a quote before it.
        private static string? NameAt(string message, int at)
        {
            if (at < message.Length && message[at] == '\'')
            {
                at++;
            }
            var end = at;
            while (end < message.Length && (message[end] == '$' || char.IsAsciiLetterOrDigit(message[end])))
            {
                end++;
            }
            return end - at > 1 && message[at] == '$' ? message[at..end] : null;
        }

        // First whether it is right and only stands in the wrong place, for a similar name would mislead then.
        private static string? ForName(string name, Place place)
        {
            var known = KnownIn(place);
            if (known.Contains(name))
            {
                return NotOnThisServer;
            }
            return place switch
            {
                Place.Field when Is(MongoOperators.FilterConditions) => $"{name} stands in the place of a field, and not inside one: {{ {name}: … }}.",
                Place.Filter when Is(MongoOperators.FieldConditions) => $"{name} stands inside a field: {{ year: {{ {name}: … }} }}.",
                Place.Field or Place.Filter when Is(MongoOperators.Stages) => $"{name} is a stage of a pipeline: db.films.aggregate([{{ {name}: … }}]).",
                Place.Field or Place.Filter when Is(MongoOperators.Expressions) => $"{name} calculates a value. A filter takes it inside $expr: {{ $expr: … }}.",
                Place.Stage when Is(MongoOperators.FieldConditions) || Is(MongoOperators.FilterConditions) => $"{name} belongs into a filter, which is a stage of its own: {{ $match: … }}.",
                Place.Stage when Is(MongoOperators.Accumulators) || Is(MongoOperators.Expressions) => $"{name} isn't a stage. It calculates a value inside one, such as $group or $project.",
                Place.Expression when Is(MongoOperators.FieldConditions) || Is(MongoOperators.FilterConditions) => $"{name} is a condition of a filter, and doesn't calculate a value.",
                Place.Accumulator when Is(MongoOperators.Expressions) => $"{name} works on one document. In $group it goes inside one that works on all of them: {{ $sum: {{ {name}: … }} }}.",
                _ => MongoWords.Nearest(name, known) is { } near ? $"Did you mean {near}?" : null
            };

            bool Is(string[] names) => names.Contains(name);
        }

        private static string[] KnownIn(Place place) => place switch
        {
            Place.Field => MongoOperators.FieldConditions,
            Place.Filter => MongoOperators.FilterConditions,
            Place.Stage => MongoOperators.Stages,
            Place.Expression => MongoOperators.Expressions,
            Place.Accumulator => MongoOperators.Accumulators,
            Place.Window => [.. MongoOperators.WindowFunctions, .. MongoOperators.Accumulators],
            _ => MongoOperators.Updates
        };
    }
}

using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The servers' words as MongoDB 8.0.40 and FerretDB 2.7.0 sent them.
    public class MongoErrorHintsTests
    {
        private static MongoDatabaseException Error(int code, string message, string? codeName = null)
            => MongoErrors.FromServer(new BsonDocument { { "ok", 0 }, { "errmsg", message }, { "code", code }, { "codeName", codeName, codeName is not null } });

        [Theory]
        // MongoDB, FerretDB: writing on a secondary, and $out there.
        [InlineData(10107, "not primary", MongoErrorHints.NotPrimary)]
        [InlineData(13435, "not primary and secondaryOk=false", MongoErrorHints.NotPrimary)]
        [InlineData(11602, "operation was interrupted", MongoErrorHints.NotPrimary)]
        [InlineData(13436, "node is not in primary or recovering state", MongoErrorHints.NoReplicaSetYet)]
        [InlineData(11000, "Index build failed: f420105b-ae6e-40a9-b375-78f35d54db2f: Collection trial.films ( 0630f744-b35d-44c3-b9d7-657871230aa6 ) :: caused by :: E11000 duplicate key error collection: trial.films index: title_1 dup key: { title: \"Alien\" }",
            MongoErrorHints.DuplicatesInTheWay)]
        [InlineData(1, "could not create exclusion constraint \"documents_rum_index_12\"", MongoErrorHints.DuplicatesInTheWay)]
        [InlineData(1, "conflicting key value violates exclusion constraint \"documents_rum_index_5\"", MongoErrorHints.DuplicateInFerretDb)]
        [InlineData(121, "Document failed validation", MongoErrorHints.ValidatorHint)]
        [InlineData(292, "PlanExecutor error during aggregation :: caused by :: Sort exceeded memory limit of 1000000 bytes, but did not opt in to external sorting.", MongoErrorHints.SortMemory)]
        [InlineData(146, "$push used too much memory and cannot spill to disk. Memory limit: 104857600 bytes", MongoErrorHints.StageMemory)]
        [InlineData(10334, "BSONObj size: 18000030 (0x112A89E) is invalid. Size must be between 0 and 16793600(16MB)", MongoErrorHints.TooLarge)]
        [InlineData(285999133, "Size 18000030 is larger than MaxDocumentSize 16777216", MongoErrorHints.TooLarge)]
        [InlineData(43, "cursor id 5 not found", MongoErrorHints.CursorGone)]
        [InlineData(26, "ns not found trial.nothing", MongoErrorHints.NoSuchCollection)]
        [InlineData(48, "target namespace exists", MongoErrorHints.NewNameTaken)]
        [InlineData(27, "text index required for $text query", MongoErrorHints.NoTextIndex)]
        [InlineData(291, "error processing query: ns=trial.films batchSize=500Tree: GEONEAR\nSort: {}\n planner returned error :: caused by :: unable to find index for $geoNear query", MongoErrorHints.NoPlaceIndex)]
        [InlineData(2, "index specified by index hint is not found: hint provided does not correspond to an existing index", MongoErrorHints.NoSuchIndex)]
        [InlineData(27, "$geoNear requires a 2d or 2dsphere index, but none were found", MongoErrorHints.NoPlaceIndex)]
        [InlineData(40603, "$geoNear was not the first stage in the pipeline.", MongoErrorHints.NotFirstPlaceStage)]
        [InlineData(115, "createIndex.collation is not implemented yet", MongoErrorHints.NoCollation)]
        // Clear as they are.
        [InlineData(11000, "E11000 duplicate key error collection: trial.users index: email_1 dup key: { email: \"ada@example.org\" }", null)]
        [InlineData(13, "not authorized on trial to execute command { insert: \"films\" }", null)]
        [InlineData(2, "$in needs an array", null)]
        [InlineData(48, "a collection 'trial.users' already exists", null)]
        [InlineData(115, "findAndModify.hint is not implemented yet", null)]
        public void An_error_has_a_hint_where_the_servers_words_do_not_help(int code, string message, string? hint)
            => Assert.Equal(hint, Error(code, message).Hint);

        [Theory]
        // A slip of the pen.
        [InlineData(2, "unknown operator: $gtr", "Did you mean $gt?")]
        [InlineData(2, "unknown operator: $GT", "Did you mean $gt?")]
        [InlineData(2, "unknown top level operator: $orr. If you have a field name that starts with a '$' symbol, consider using $getField or $setField", "Did you mean $or?")]
        [InlineData(40324, "Unrecognized pipeline stage name: '$mach'", "Did you mean $match?")]
        [InlineData(40324, "Unrecognized pipeline stage name: $mach", "Did you mean $match?")]
        [InlineData(168, "Unrecognized expression '$multply'", "Did you mean $multiply?")]
        [InlineData(31325, "Invalid $project :: caused by :: Unknown expression $divid", "Did you mean $divide?")]
        [InlineData(15952, "unknown group operator '$summ'", "Did you mean $sum?")]
        [InlineData(9, "Unknown modifier: $sett. Expected a valid update modifier or pipeline-style update specified as an array", "Did you mean $set?")]
        [InlineData(9, "Unrecognized window function, $rnk", "Did you mean $rank?")]
        // The right name in the wrong place.
        [InlineData(2, "unknown operator: $or", "$or stands in the place of a field, and not inside one: { $or: … }.")]
        [InlineData(2, "unknown top level operator: $gt. If you …", "$gt stands inside a field: { year: { $gt: … } }.")]
        [InlineData(2, "unknown top level operator: $match. If you …", "$match is a stage of a pipeline: db.films.aggregate([{ $match: … }]).")]
        [InlineData(2, "unknown operator: $toLower", "$toLower calculates a value. A filter takes it inside $expr: { $expr: … }.")]
        [InlineData(40324, "Unrecognized pipeline stage name: '$gt'", "$gt belongs into a filter, which is a stage of its own: { $match: … }.")]
        [InlineData(40324, "Unrecognized pipeline stage name: '$sum'", "$sum isn't a stage. It calculates a value inside one, such as $group or $project.")]
        [InlineData(168, "Unrecognized expression '$exists'", "$exists is a condition of a filter, and doesn't calculate a value.")]
        [InlineData(15952, "Unknown group operator $add", "$add works on one document. In $group it goes inside one that works on all of them: { $sum: { $add: … } }.")]
        // Known here, and not to the server: an older one, or FerretDB.
        [InlineData(40324, "Unrecognized pipeline stage name: $planCacheStats", MongoErrorHints.NotOnThisServer)]
        // Nothing near, and nothing to read.
        [InlineData(2, "unknown operator: $nope", null)]
        [InlineData(2, "unknown operator: ", null)]
        [InlineData(2, "unknown operator: '", null)]
        [InlineData(2, "unknown operator: $", null)]
        [InlineData(2, "unknown operator: gt", null)]
        public void An_unknown_name_has_the_one_that_was_meant(int code, string message, string? hint) => Assert.Equal(hint, Error(code, message).Hint);

        [Fact]
        public void The_hint_and_the_detail_stand_under_the_message()
        {
            var describer = new MongoErrorDescriber();

            Assert.Equal("ns not found (NamespaceNotFound).\nHINT: " + MongoErrorHints.NoSuchCollection, describer.Describe(Error(26, "ns not found", "NamespaceNotFound")));
            Assert.Equal("text\nDETAIL: a\nb\nHINT: c", describer.Describe(new MongoDatabaseException("text") { Detail = "a\nb", Hint = "c" }));
            Assert.Equal("text. More.\nDETAIL: a\nHINT: c", describer.Describe(new MongoDatabaseException("text") { Detail = "a", Hint = "c" }.With("More.")));
        }

        // The place in the server's own code, and the whole query, say nothing to the user.
        [Theory]
        [InlineData("PlanExecutor error during aggregation :: caused by :: $add only supports numeric or date types, not string", "$add only supports numeric or date types, not string")]
        [InlineData("Plan executor error during findAndModify :: caused by :: Document failed validation", "Document failed validation")]
        [InlineData("Executor error during find command: trial.big :: caused by :: Sort exceeded memory limit", "Sort exceeded memory limit")]
        [InlineData("Failed to optimize pipeline :: caused by :: can't $divide by zero", "can't $divide by zero")]
        [InlineData("error processing query: ns=trial.films batchSize=500Tree: $and\nSort: {}\nProj: {}\n planner returned error :: caused by :: bad hint", "bad hint")]
        [InlineData("Index build failed: f420105b: collection scan stopped. totalRecords: 3; durationMillis: 1ms :: caused by :: cannot index parallel arrays [a] [b]", "cannot index parallel arrays [a] [b]")]
        [InlineData("Index build failed: f420105b: Collection trial.films ( 0630f744 ) :: caused by :: collection scan stopped. totalRecords: 3 :: caused by :: E11000", "E11000")]
        // A reason with a reason of its own.
        [InlineData("Invalid $project :: caused by :: Unknown expression $divid", "Invalid $project: Unknown expression $divid")]
        [InlineData("PlanExecutor error during aggregation :: caused by :: ", "PlanExecutor error during aggregation :: caused by :: ")]
        public void A_servers_message_begins_with_the_reason(string message, string expected) => Assert.Equal(expected, MongoErrors.Describe(message, null));

        // Each hint names what is there.
        [Fact]
        public void No_name_is_there_twice_and_each_has_its_sign()
            => Assert.All([MongoOperators.Stages, MongoOperators.FieldConditions, MongoOperators.FilterConditions, MongoOperators.Updates, MongoOperators.Accumulators,
                MongoOperators.WindowFunctions, MongoOperators.Expressions, MongoOperators.Parts], names =>
            {
                Assert.All(names, name => Assert.StartsWith("$", name));
                Assert.Equal(names.Length, names.Distinct().Count());
                Assert.DoesNotContain("$where", names);
                Assert.DoesNotContain("$function", names);
                Assert.DoesNotContain("$accumulator", names);
            });
    }
}

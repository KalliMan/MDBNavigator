using static MDBNavigator.Providers.MongoDb.Tests.MongoScriptTesting;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What isn't read as a command: the message, the place, and whether it counts as an attempt at something the app keeps away.
    public class MongoRefusalTests
    {
        private static void Refuses(string marked, string beginning, bool isRefusal = false)
        {
            var error = Error(marked);
            Assert.StartsWith(beginning, error.Message);
            Assert.Equal(isRefusal, error.IsRefusal);
        }

        [Theory]
        [InlineData("¦use sakila", "\"use\" isn't there. Choose the database above the editor")]
        [InlineData("¦show collections", "\"show\" isn't there. The tree shows")]
        [InlineData("¦it", "The whole result is shown")]
        [InlineData("¦var x = db.films.find()", MongoMissing.NoShell)]
        [InlineData("¦for (const x of y) { }", MongoMissing.NoShell)]
        [InlineData("¦x = 5", MongoMissing.NoShell)]
        [InlineData("¦print('a')", MongoMissing.NoShell)]
        [InlineData("¦(db.films.find())", MongoMissing.NoShell)]
        [InlineData("¦{ find: 'films' }", MongoMissing.NoShell)]
        [InlineData("¦5", MongoMissing.NoShell)]
        [InlineData("¦`a`", MongoMissing.NoShell)]
        [InlineData("¦}", MongoMissing.NoShell)]
        [InlineData("¦'abc", MongoTokens.UnclosedText)]
        [InlineData("¦/* abc", MongoTokens.UnclosedComment)]
        [InlineData("¦SELECT * FROM films", "This isn't a command of MongoDB, which doesn't read SQL.")]
        [InlineData("¦Db.films.find()", "It is written db, in small letters.")]
        public void A_statement_begins_with_db(string marked, string message) => Refuses(marked, message);

        [Theory]
        [InlineData("db¦", MongoCommandReader.NoCommand)]
        [InlineData("db.films¦", MongoCommandReader.OnlyCollection)]
        [InlineData("db['films']¦", MongoCommandReader.OnlyCollection)]
        [InlineData("db.getCollection('films')¦", MongoCommandReader.OnlyCollection)]
        [InlineData("db.films.¦find", "find needs brackets: find(filter, projection).")]
        [InlineData("db.getCollection('films').¦find", "find needs brackets: find(filter, projection).")]
        [InlineData("db.¦stats", "stats needs brackets: stats().")]
        [InlineData("db.¦runCommand", "runCommand isn't available here. Use the methods of the collections and of the database.")]
        [InlineData("db.¦adminCommand", "adminCommand isn't available here.")]
        [InlineData("db.¦createUser", "createUser isn't available here.")]
        [InlineData("db.films.¦insert", "insert is no longer there. Use insertOne")]
        [InlineData("db.getCollection('films').¦mapReduce", "mapReduce")]
        [InlineData("db.¦", MongoCommandReader.PlainNameExpected)]
        [InlineData("db.films.¦({})", MongoCommandReader.PlainNameExpected)]
        [InlineData("db¦()", MongoCommandReader.PlainNameExpected)]
        [InlineData("db.my¦-films.find()", MongoCommandReader.PlainNameExpected)]
        [InlineData("db¦.2006films.find()", MongoCommandReader.PlainNameExpected)]
        [InlineData("db.¦'films'.find()", MongoCommandReader.PlainNameExpected)]
        [InlineData("db[¦films].find()", "The name of a collection in quotes is missing here")]
        [InlineData("db['films'¦.find()", "\",\" or \"]\" is missing here.")]
        [InlineData("db.films ¦= 5", MongoMissing.NoShell)]
        [InlineData("db.films ¦films", MongoCommandReader.OnlyCollection)]
        [InlineData("db.getCollection(¦5).find()", "The name of the collection is a text in quotes.")]
        [InlineData("db.¦getCollection().find()", "Something is missing in the brackets: getCollection(\"name\").")]
        [InlineData("db.getCollection(¦'').find()", MongoCommandReader.BadCollectionName)]
        [InlineData("db.getCollection(¦'a$b').find()", MongoCommandReader.BadCollectionName)]
        [InlineData("db.getCollection(¦'a\\0').find()", MongoCommandReader.BadCollectionName)]
        [InlineData("db.¦$cmd.findOne({ ping: 1 })", MongoCommandReader.BadCollectionName)]
        [InlineData("db[¦''].find()", MongoCommandReader.BadCollectionName)]
        [InlineData("db.createCollection(¦'a$b')", MongoCommandReader.BadCollectionName)]
        [InlineData("db.createView('v', ¦'a$b', [])", MongoCommandReader.BadCollectionName)]
        [InlineData("db.films.renameCollection(¦'')", MongoCommandReader.BadCollectionName)]
        public void A_path_leads_to_a_method(string marked, string message) => Refuses(marked, message);

        [Theory]
        [InlineData("db.films.updateOne({}, ¦[])")]
        [InlineData("db.films.updateMany({}, ¦{ $set: {} })")]
        [InlineData("db.films.updateMany({}, ¦{ $set: {}, $unset: {} }, { upsert: false })")]
        [InlineData("db.films.findOneAndUpdate({}, ¦{ $set: {} })")]
        [InlineData("db.films.findOneAndUpdate({}, ¦[])")]
        public void An_update_that_changes_nothing_is_a_mistake(string marked) => Refuses(marked, MongoCall.EmptyUpdate);

        [Theory]
        [InlineData("returnDocument: 'before', ¦returnNewDocument: true", "returnDocument and returnNewDocument say the same thing in two ways.")]
        [InlineData("returnNewDocument: true, upsert: true, ¦returnOriginal: false", "returnNewDocument and returnOriginal say the same thing in two ways.")]
        public void Which_document_comes_back_is_said_once(string options, string message)
            => Refuses($"db.films.findOneAndUpdate({{}}, {{ $set: {{ a: 1 }} }}, {{ {options} }})", message);

        // In numbers, so that no editor makes plain ones of them.
        [Theory]
        [InlineData(0x201C)]
        [InlineData(0x201D)]
        [InlineData(0x201E)]
        [InlineData(0x2018)]
        [InlineData(0x2019)]
        [InlineData(0x00AB)]
        [InlineData(0x00B4)]
        public void Curly_quotes_are_named(int quote)
        {
            var c = (char)quote;

            Refuses($"db.films.find({{ a: ¦{c}hello{c} }})", MongoTokens.CurlyQuote);
            Refuses($"db.films.find({{ ¦{c}a{c}: 1 }})", MongoTokens.CurlyQuote);
            Refuses($"db.getCollection(¦{c}films{c}).find()", MongoTokens.CurlyQuote);
            Refuses($"db[¦{c}films{c}].find()", MongoTokens.CurlyQuote);
            // Inside plain ones they are characters like all others.
            Assert.Equal($"{c}", Value($"'{c}'"));
        }

        [Fact]
        public void A_name_in_a_message_keeps_its_characters()
        {
            var film = char.ConvertFromUtf32(0x1F3AC);
            var half = film[..1];

            Assert.Equal($"\"a{film}b\"", MongoWords.Quoted($"a{film}b"));
            Assert.Equal("\"a?b?\"", MongoWords.Quoted($"a{half}b\n"));
            Assert.Equal($"\"{new string('a', 60)}\"", MongoWords.Quoted(new string('a', 60)));
            Assert.Equal($"\"{new string('a', 60)}…\"", MongoWords.Quoted(new string('a', 61)));
            // Never half of one, where the name is cut.
            Assert.Equal($"\"{new string('a', 59)}…\"", MongoWords.Quoted(new string('a', 59) + film));
            Refuses($"db.films.find({{ '{film}' ¦5 }})", $"\":\" and a value are missing here, after the name of the field \"{film}\".");
        }

        [Theory]
        [InlineData("db.films.¦fnd()", "A collection has no method \"fnd\" here. Did you mean find?")]
        [InlineData("db.films.¦FindOne()", "A collection has no method \"FindOne\" here. Did you mean findOne?")]
        [InlineData("db.films.¦getIndices()", "A collection has no method \"getIndices\" here. Did you mean getIndexes?")]
        [InlineData("db.films.¦updateOen({}, {})", "A collection has no method \"updateOen\" here. Did you mean updateOne?")]
        [InlineData("db.films.¦isCapped()", "A collection has no method \"isCapped\" here. There are: find, findOne, aggregate, ")]
        [InlineData("db.¦getCollectionName()", "The database has no method \"getCollectionName\" here. Did you mean getCollectionNames?")]
        [InlineData("db.¦version()", "The database has no method \"version\" here. There are: getCollectionNames, ")]
        [InlineData("db.¦find()", "find needs a collection: db.films.find(…).")]
        [InlineData("db.¦remove({})", "remove needs a collection: db.films.remove(…).")]
        [InlineData("db.films.find().¦sotr({})", "The result of find has no method \"sotr\" here. Did you mean sort?")]
        [InlineData("db.films.find().¦objsLeftInBatch()", "The result of find has no method \"objsLeftInBatch\" here. There are: sort, limit, ")]
        [InlineData("db.films.aggregate([]).¦exlpain()", "The result of aggregate has no method \"exlpain\" here. Did you mean explain?")]
        public void An_unknown_method_names_the_nearest_one(string marked, string message) => Refuses(marked, message);

        [Theory]
        [InlineData("db.films.¦insert({})", "insert is no longer there. Use insertOne")]
        [InlineData("db.films.¦update({}, {})", "update is no longer there. Use updateOne")]
        [InlineData("db.films.¦remove({})", "remove is no longer there. Use deleteOne")]
        [InlineData("db.films.¦save({})", "save is no longer there.")]
        [InlineData("db.films.¦findAll()", "There is no findAll. Use find().")]
        [InlineData("db.films.¦findAndModify({})", "findAndModify isn't there.")]
        [InlineData("db.films.¦ensureIndex({})", "ensureIndex is no longer there. Use createIndex.")]
        [InlineData("db.films.¦createIndexes([])", "createIndexes isn't there.")]
        [InlineData("db.films.¦dropIndexes()", "dropIndexes isn't there.")]
        [InlineData("db.films.¦bulkWrite([])", "bulkWrite isn't there.")]
        [InlineData("db.films.¦explain().find()", "Write explain at the end")]
        [InlineData("db.films.¦watch()", "watch isn't there")]
        [InlineData("db.films.¦stats()", "stats isn't there for a collection.")]
        [InlineData("db.films.¦group({})", "group is no longer there.")]
        [InlineData("db.¦aggregate([])", "aggregate needs a collection here")]
        [InlineData("db.¦watch()", "watch isn't there")]
        [InlineData("db.¦printCollectionStats()", "printCollectionStats isn't there.")]
        [InlineData("db.films.find().¦forEach(x => print(x))", "forEach takes a function")]
        [InlineData("db.films.find().¦map(x => x.a)", "map takes a function")]
        [InlineData("db.films.find().¦next()", "The whole result is shown")]
        [InlineData("db.films.find().¦hasNext()", "The whole result is shown")]
        [InlineData("db.films.find().¦size()", "size isn't there. Use count().")]
        [InlineData("db.films.find().¦itcount()", "itcount isn't there. Use count().")]
        [InlineData("db.films.find().¦length()", "length isn't there. Use count().")]
        [InlineData("db.films.find().¦batchSize(5)", "batchSize isn't there")]
        [InlineData("db.films.find().¦project({})", "project isn't there. Use projection(")]
        [InlineData("db.films.find().¦readPref('primary')", "readPref isn't there.")]
        [InlineData("db.films.find().¦tailable()", "tailable isn't there")]
        [InlineData("db.films.aggregate([]).¦sort({ a: 1 })", "sort can only follow find. In a pipeline it is a stage: { $sort: { year: 1 } }.")]
        [InlineData("db.films.aggregate([]).¦limit(5)", "limit can only follow find. In a pipeline it is a stage: { $limit: 10 }.")]
        [InlineData("db.films.aggregate([]).¦projection({})", "projection can only follow find. In a pipeline it is a stage: { $project: { title: 1 } }.")]
        [InlineData("db.films.aggregate([]).¦count()", "count can only follow find. In a pipeline it is a stage: { $count: \"films\" }.")]
        [InlineData("db.films.aggregate([]).¦maxTimeMS(5)", "maxTimeMS can only follow find. For a pipeline it is an option: aggregate([…], { maxTimeMS: … }).")]
        public void What_people_know_from_a_shell_says_what_to_do_instead(string marked, string message) => Refuses(marked, message);

        [Theory]
        [InlineData("db.¦runCommand({ ping: 1 })", "runCommand isn't available here.")]
        [InlineData("db.¦adminCommand({ ping: 1 })", "adminCommand isn't available here.")]
        [InlineData("db.¦getSiblingDB('admin').films.find()", "getSiblingDB isn't available here.")]
        [InlineData("db.¦getMongo()", "getMongo isn't available here.")]
        [InlineData("db.¦dropDatabase()", "dropDatabase isn't available here.")]
        [InlineData("db.¦eval('1')", "eval isn't available here: it runs JavaScript")]
        [InlineData("db.¦createUser({})", "createUser isn't available here.")]
        [InlineData("db.¦shutdownServer()", "shutdownServer isn't available here.")]
        [InlineData("db.¦killOp(1)", "killOp isn't available here.")]
        [InlineData("¦rs.status()", "Replica sets and sharded clusters aren't managed here.")]
        [InlineData("db.films.¦mapReduce(function () {}, function () {}, {})", "mapReduce isn't available here: it runs JavaScript")]
        // Server-side JavaScript, wherever it is and however it is written.
        [InlineData("db.films.find({ ¦$where: 'true' })", "$where isn't available here")]
        [InlineData("db.films.find({ ¦\"$where\": 'true' })", "$where isn't available here")]
        [InlineData("db.films.find({ ¦'\\x24where': 'true' })", "$where isn't available here")]
        [InlineData("db.films.find({ ¦'\\u0024wh\\ere': 'true' })", "$where isn't available here")]
        [InlineData("db.films.find({ $and: [{ $nor: [{ ¦$where: 'true' }] }] })", "$where isn't available here")]
        [InlineData("db.films.findOne({ a: 1, ¦$where: function () { return true } })", "$where isn't available here")]
        [InlineData("db.films.find({}, { a: { ¦$function: {} } })", "$function isn't available here")]
        [InlineData("db.films.find({ $expr: { ¦$function: { body: 'x', args: [], lang: 'js' } } })", "$function isn't available here")]
        [InlineData("db.films.aggregate([{ $group: { _id: 1, a: { ¦$accumulator: {} } } }])", "$accumulator isn't available here")]
        [InlineData("db.films.aggregate([{ $lookup: { from: 'a', as: 'b', pipeline: [{ $match: { ¦$where: '1' } }] } }])", "$where isn't available here")]
        [InlineData("db.films.aggregate([{ $project: { a: { ¦$_internalJsEmit: {} } } }])", "\"$_internalJsEmit\" is an operator that MongoDB keeps for itself.")]
        [InlineData("db.films.updateOne({ ¦$where: '1' }, { $set: { a: 1 } })", "$where isn't available here")]
        [InlineData("db.films.updateOne({}, [{ $set: { a: { ¦$function: {} } } }])", "$function isn't available here")]
        [InlineData("db.films.updateOne({}, { $set: { a: 1 } }, { arrayFilters: [{ ¦$where: '1' }] })", "$where isn't available here")]
        [InlineData("db.films.deleteMany({ ¦$where: '1' })", "$where isn't available here")]
        [InlineData("db.films.countDocuments({ ¦$where: '1' })", "$where isn't available here")]
        [InlineData("db.films.distinct('a', { ¦$where: '1' })", "$where isn't available here")]
        [InlineData("db.films.createIndex({ a: 1 }, { partialFilterExpression: { ¦$where: '1' } })", "$where isn't available here")]
        [InlineData("db.createView('v', 'films', [{ $project: { a: { ¦$function: {} } } }])", "$function isn't available here")]
        [InlineData("db.films.insertOne({ a: { ¦$code: 'x' } })", "$code isn't available here")]
        [InlineData("db.films.insertOne({ a: ¦Code('x') })", "Code isn't available here")]
        public void What_the_app_keeps_away_counts_as_refused(string marked, string message) => Refuses(marked, message, isRefusal: true);

        [Theory]
        [InlineData("db.films.find({}, {}, ¦{})", "That is more than find takes: find(filter, projection).")]
        [InlineData("db.films.drop(¦true)", "Nothing goes into these brackets: drop().")]
        [InlineData("db.films.countDocuments({}, ¦{})", "That is more than countDocuments takes: countDocuments(filter).")]
        [InlineData("db.films.aggregate([], {}, ¦{})", "That is more than aggregate takes")]
        [InlineData("db.films.¦insertOne()", "Something is missing in the brackets: insertOne(document).")]
        [InlineData("db.films.¦deleteOne()", "Something is missing in the brackets: deleteOne(filter).")]
        [InlineData("db.films.¦deleteMany()", "Something is missing in the brackets: deleteMany(filter).")]
        [InlineData("db.films.¦updateOne({})", "Something is missing in the brackets: updateOne(filter, update, options).")]
        [InlineData("db.films.¦distinct()", "Something is missing in the brackets: distinct(\"field\", filter).")]
        [InlineData("db.¦createView('a', 'b')", "Something is missing in the brackets: createView(")]
        [InlineData("db.films.find().¦sort()", "Something is missing in the brackets: sort({ year: 1 }).")]
        [InlineData("db.films.find().¦limit()", "Something is missing in the brackets: limit(10).")]
        [InlineData("db.films.find().count(¦true)", "Nothing goes into these brackets: count().")]
        [InlineData("db.films.find().explain('queryPlanner', ¦1)", "That is more than explain takes: explain(\"executionStats\").")]
        public void The_number_of_arguments_is_checked(string marked, string message) => Refuses(marked, message);

        [Theory]
        [InlineData("db.films.find(¦null)", "The filter of find is a document in braces")]
        [InlineData("db.films.find(¦'a')", "The filter of find is a document in braces")]
        [InlineData("db.films.find(¦[])", "The filter of find is a document in braces")]
        [InlineData("db.films.find(¦ObjectId())", "The filter of find is a document in braces")]
        // Extended JSON is a value, not a document.
        [InlineData("db.films.find(¦{ $oid: '64a1b2c3d4e5f60718293a4b' })", "The filter of find is a document in braces")]
        [InlineData("db.films.find({}, ¦1)", "The list of fields of find is a document in braces")]
        [InlineData("db.films.find().sort(¦'title')", "The order of sort is a document in braces")]
        [InlineData("db.films.find().limit(¦-1)", "limit takes a whole number, 0 or more.")]
        [InlineData("db.films.find().limit(¦1.5)", "limit takes a whole number, 0 or more.")]
        [InlineData("db.films.find().limit(¦'5')", "limit takes a whole number, 0 or more.")]
        [InlineData("db.films.find().skip(¦2147483648)", "skip takes a whole number, 0 or more.")]
        [InlineData("db.films.find().hint(¦1)", "hint takes the name of an index in quotes, or its keys in braces.")]
        [InlineData("db.films.find().explain(¦true)", "explain takes \"queryPlanner\"")]
        [InlineData("db.films.find().explain(¦'all')", "explain takes \"queryPlanner\"")]
        [InlineData("db.films.aggregate(¦'a')", "A stage of aggregate is a document in braces")]
        [InlineData("db.films.aggregate({}, ¦[])", "A stage of aggregate is a document in braces")]
        [InlineData("db.films.aggregate([{ $match: {} }, ¦5])", "Each of these is a document in braces.")]
        [InlineData("db.films.aggregate([], ¦[])", "The options of aggregate are a document in braces, such as { allowDiskUse: … }.")]
        [InlineData("db.films.distinct(¦{ a: 1 })", "The field of distinct is a text in quotes.")]
        [InlineData("db.films.insertOne(¦[{}])", "The document of insertOne is a document in braces")]
        [InlineData("db.films.insertMany(¦{})", "insertMany takes a list of documents in square brackets, such as [{ … }, { … }].")]
        [InlineData("db.films.insertMany(¦[])", "There is no document in this list.")]
        [InlineData("db.films.insertMany([{}, {}, ¦null])", "Each of these is a document in braces.")]
        [InlineData("db.films.updateOne({}, ¦{})", "updateOne needs update operators")]
        [InlineData("db.films.updateMany({}, { ¦a: 1 })", "updateMany needs update operators")]
        [InlineData("db.films.updateOne({}, { $set: { a: 1 }, ¦b: 2 })", "updateOne needs update operators")]
        [InlineData("db.films.updateOne({}, [¦1])", "Each of these is a document in braces.")]
        [InlineData("db.films.findOneAndUpdate({}, { ¦a: 1 })", "findOneAndUpdate needs update operators")]
        [InlineData("db.films.replaceOne({}, { ¦$set: { a: 1 } })", "replaceOne takes a whole new document, without update operators. For those, use updateOne.")]
        [InlineData("db.films.findOneAndReplace({}, { a: 1, ¦$set: { a: 1 } })", "findOneAndReplace takes a whole new document, without update operators. For those, use findOneAndUpdate.")]
        [InlineData("db.films.createIndex(¦'title')", "The keys of an index are a document")]
        [InlineData("db.films.createIndex(¦{})", "The keys of an index are a document")]
        [InlineData("db.films.createIndex({ a: 1, ¦b: 0 })", "The keys of an index are a document")]
        [InlineData("db.films.createIndex({ ¦a: true })", "The keys of an index are a document")]
        [InlineData("db.films.dropIndex(¦'*')", "Only one index at a time is dropped here")]
        [InlineData("db.films.dropIndex(¦['a'])", "dropIndex takes the name of an index in quotes")]
        [InlineData("db.createView('v', 'films', ¦{ $match: {} })", "The stages of a view are in square brackets")]
        public void The_kind_of_an_argument_is_checked(string marked, string message) => Refuses(marked, message);

        [Theory]
        [InlineData("db.films.updateOne({}, { $set: { a: 1 } }, { ¦upser: true })", "updateOne has no option \"upser\" here. Did you mean upsert?")]
        [InlineData("db.films.updateOne({}, { $set: { a: 1 } }, { hint: 'a', ¦writeConcern: {} })", "updateOne has no option \"writeConcern\" here. It takes: upsert, arrayFilters, collation, hint.")]
        [InlineData("db.films.updateOne({}, { $set: { a: 1 } }, { ¦upsert: 1 })", "The option upsert is true or false.")]
        [InlineData("db.films.updateOne({}, { $set: { a: 1 } }, { ¦arrayFilters: {} })", "The option arrayFilters is a list of documents")]
        [InlineData("db.films.updateOne({}, { $set: { a: 1 } }, { ¦hint: 1 })", "The option hint is the name of an index")]
        [InlineData("db.films.aggregate([], { ¦maxTimeMS: -1 })", "The option maxTimeMS is a whole number, 0 or more.")]
        [InlineData("db.films.aggregate([], { ¦explain: true })", "aggregate has no option \"explain\" here.")]
        [InlineData("db.films.insertMany([{}], { ¦ordered: 'no' })", "The option ordered is true or false.")]
        [InlineData("db.films.findOneAndUpdate({}, { $set: { a: 1 } }, { ¦returnDocument: 'new' })", "The option returnDocument is \"before\" or \"after\".")]
        [InlineData("db.films.findOneAndReplace({}, {}, { ¦arrayFilters: [] })", "findOneAndReplace has no option \"arrayFilters\" here.")]
        [InlineData("db.films.createIndex({ a: 1 }, { ¦name: 5 })", "The option name is a text in quotes.")]
        [InlineData("db.films.createIndex({ a: 1 }, { ¦min: 'a' })", "The option min is a number.")]
        [InlineData("db.films.createIndex({ a: 1 }, { ¦weights: 1 })", "The option weights is a document in braces.")]
        [InlineData("db.createCollection('a', { ¦capped: true })", "createCollection has no option \"capped\" here. It takes: collation.")]
        public void Options_are_known_and_of_their_kind(string marked, string message) => Refuses(marked, message);

        [Theory]
        [InlineData("db.films.find() ¦db.films.find()", MongoCommandReader.EndExpected)]
        [InlineData("db.films.find()¦[0]", MongoCommandReader.EndExpected)]
        [InlineData("db.films.find()¦)", MongoCommandReader.EndExpected)]
        [InlineData("db.films.find() ¦+ 1", MongoTokens.Calculation)]
        [InlineData("db.films.find()¦.5", MongoCommandReader.EndExpected)]
        [InlineData("db.films.find().¦", "A name is missing here. After find(…) there can be: sort, ")]
        [InlineData("db.films.find().sort¦", "sort needs brackets: sort(…).")]
        [InlineData("db.films.findOne()¦.sort({})", "Nothing can follow findOne(…).")]
        [InlineData("db.films.deleteMany({})¦.explain()", "explain can only follow find and aggregate, not deleteMany. To see how the documents are found, explain a find with the same filter: ")]
        [InlineData("db.films.updateOne({}, { $set: { a: 1 } })¦.explain('executionStats')", "explain can only follow find and aggregate, not updateOne. To see")]
        [InlineData("db.films.insertOne({})¦.explain()", "explain can only follow find and aggregate, not insertOne.")]
        [InlineData("db.films.aggregate([{ $match: {} }, ¦{ $changeStream: {} }])", "$changeStream isn't there: it waits for changes and never ends")]
        [InlineData("db.films.aggregate(¦{ $changeStream: {} })", "$changeStream isn't there: it waits for changes and never ends")]
        [InlineData("db.films.insertOne({})¦.insertedId", "Nothing can follow insertOne(…).")]
        [InlineData("db.films.find().count()¦.sort({})", "Nothing can follow count(…).")]
        [InlineData("db.films.find().explain()¦.queryPlanner", "Nothing can follow explain(…).")]
        [InlineData("db.films.find().toArray()¦.length", "Nothing can follow toArray(…).")]
        [InlineData("db.stats()¦.objects", MongoCommandReader.EndExpected)]
        public void Nothing_follows_the_end_of_a_command(string marked, string message) => Refuses(marked, message);

        // A mistake in the text, not an attempt at something the app keeps away. Until this was read here, it ended as an error of the app's own.
        [Theory]
        [InlineData("db.films.countDocuments(¦{ $merge: 1 })")]
        [InlineData("db.films.countDocuments(¦{ $or: [{ $out: 1 }] })")]
        [InlineData("db.films.count(¦{ a: { $out: 1 } })")]
        [InlineData("db.films.find({ $out: 1 }).¦count()")]
        [InlineData("db.films.find({ a: { $elemMatch: { $merge: 1 } } }).limit(5).¦count()")]
        public void A_count_has_no_stage_that_writes_in_its_filter(string marked) => Refuses(marked, MongoCommandReader.NoOutputInFilter);

        [Fact]
        public void A_long_or_strange_name_doesn_t_spoil_a_message()
        {
            var error = MongoScript.Read($"db.films.{new string('x', 5000)}()").Failure!.Error;
            Assert.StartsWith($"A collection has no method \"{new string('x', 60)}…\" here.", error.Message);

            var smile = char.ConvertFromUtf32(0x1F600);
            Assert.Contains($"\"{new string('x', 59)}…\"", MongoScript.Read($"db.films.find({{ '{new string('x', 59)}{smile}' 1 }})").Failure!.Error.Message);
            Assert.Contains("\"a??b\"", MongoScript.Read("db.films.find({ 'a\\r\\nb' 1 })").Failure!.Error.Message);
        }
    }
}

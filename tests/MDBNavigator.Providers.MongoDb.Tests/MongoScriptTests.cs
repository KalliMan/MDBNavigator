using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using System.Diagnostics;
using System.Text;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // A script as a whole: its statements and their places, what a mistake in one of them does, the limits, and texts made to do harm.
    public class MongoScriptTests
    {
        [Fact]
        public void A_script_is_read_statement_by_statement()
        {
            const string Text = "// films\ndb.films.find({ year: 2006 })\n  .limit(5);\n\r\ndb.films.count(); db.stats()\n";

            var script = MongoScript.Read(Text);

            Assert.Null(script.Failure);
            Assert.Equal([typeof(MongoFind), typeof(MongoEstimatedCount), typeof(MongoDatabaseStats)], script.Statements.Select(statement => statement.Command.GetType()));
            Assert.Equal([2, 5, 5], script.Statements.Select(statement => statement.Line));
            Assert.Equal(["db.films.find({ year: 2006 })\n  .limit(5)", "db.films.count()", "db.stats()"],
                script.Statements.Select(statement => Text.Substring(statement.Offset, statement.Length)));
        }

        [Theory]
        [InlineData("")]
        [InlineData(" ;\n; ")]
        [InlineData("// db.films.find()\n/* db.films.drop() */")]
        public void Nothing_but_comments_is_no_statement(string text)
        {
            var script = MongoScript.Read(text);

            Assert.Empty(script.Statements);
            Assert.Null(script.Failure);
        }

        // Nothing runs then, so no statement is returned. The place is that of the whole text.
        [Fact]
        public void One_mistake_refuses_the_whole_script()
        {
            const string Text = "db.films.drop()\n\n/* a */ db.films.find({ year: x });\ndb.films.count(1)";

            var script = MongoScript.Read(Text);

            Assert.Empty(script.Statements);
            var failure = script.Failure!;
            Assert.Equal(Text.IndexOf('x'), failure.Error.Offset);
            Assert.Equal((1, 3, 3), (failure.Statement.StatementIndex, failure.Statement.StatementCount, failure.Statement.Line));
            Assert.Equal(Text.IndexOf("db.films.find", StringComparison.Ordinal), failure.Statement.Offset);
        }

        [Fact]
        public void The_describer_gives_the_place_and_the_reason()
        {
            var describer = new MongoErrorDescriber();
            const string Mistake = "db.a.count();\ndb.a.fnd()";
            const string Refused = "db.a.find({ $where: '1' })";
            StatementStarted Statement(string text) => MongoScript.Read(text).Failure!.Statement;
            MongoScriptException Error(string text) => MongoScript.Read(text).Failure!.Error;

            Assert.True(describer.Recognises(Error(Mistake)));
            Assert.Equal(Mistake.IndexOf("fnd", StringComparison.Ordinal), describer.OffsetInScript(Error(Mistake), Mistake, Statement(Mistake)));
            Assert.Equal(Error(Mistake).Message, describer.Describe(Error(Mistake)));
            Assert.Equal(DatabaseErrorKind.Other, describer.Classify(Error(Mistake)));
            Assert.Equal(DatabaseErrorKind.PermissionDenied, describer.Classify(Error(Refused)));
            Assert.False(describer.IsCancellation(Error(Mistake)));
            // A place outside the text is none, and neither is the server's error.
            Assert.Null(describer.OffsetInScript(Error(Mistake), "db", Statement(Mistake)));
            Assert.Null(describer.OffsetInScript(new MongoDatabaseException("x"), Mistake, Statement(Mistake)));
            Assert.Equal(DatabaseErrorKind.PermissionDenied, describer.Classify(new MongoDatabaseException("x", MongoErrors.Unauthorized)));
            Assert.Equal(DatabaseErrorKind.LimitReached, describer.Classify(new MongoDatabaseException("x", MongoErrors.MaxTimeMSExpired)));
        }

        [Fact]
        public void The_length_of_a_script_is_limited()
        {
            const string Command = "db.a.find()";
            Assert.Null(MongoScript.Read(Command.PadRight(MongoScriptLimits.MaxScriptLength)).Failure);

            var failure = MongoScript.Read(Command.PadRight(MongoScriptLimits.MaxScriptLength + 1)).Failure!;
            Assert.Equal("This text is longer than 1,000,000 characters, the most that is read at once. Run it in parts.", failure.Error.Message);
            Assert.Null(failure.Error.Offset);
            Assert.Equal((0, 1, 1, 0), (failure.Statement.StatementIndex, failure.Statement.StatementCount, failure.Statement.Line, failure.Statement.Offset));
        }

        [Fact]
        public void The_number_of_statements_is_limited()
        {
            var text = Repeat("db.a.find()\n", MongoScriptLimits.MaxStatements);
            Assert.Equal(MongoScriptLimits.MaxStatements, MongoScript.Read(text).Statements.Count);
            Assert.Equal(MongoScriptLimits.MaxStatements, MongoScript.Read(text).Statements[^1].Line);

            Assert.Equal("These are more than 10,000 commands, the most that is run at once. Run them in parts.", MongoScript.Read(text + "db.a.find()").Failure!.Error.Message);
        }

        // The ( of the call is one of the levels. What is allowed can also be sent: the driver refuses more than 100 levels, and a command
        // puts a few around the value.
        [Theory]
        [InlineData("[", "]")]
        [InlineData("{ a: ", " }")]
        public void The_depth_is_limited_to_what_can_be_sent(string open, string close)
        {
            static string Text(string open, string close, int levels) => $"db.a.insertOne({{ a: {Repeat(open, levels)}1{Repeat(close, levels)} }})";
            var levels = MongoScriptLimits.MaxDepth - 2;

            var document = Assert.IsType<MongoInsertOne>(MongoScript.Read(Text(open, close, levels)).Statements.Single().Command).Document;
            var command = new BsonDocument("explain", new BsonDocument("update", new BsonArray { new BsonDocument("u", new BsonArray { document }) }));
            Assert.NotEmpty(command.ToBson());

            var error = MongoScript.Read(Text(open, close, levels + 1)).Failure!.Error;
            Assert.Equal(MongoTokens.TooDeep, error.Message);
            Assert.Equal("db.a.insertOne({ a: ".Length + levels * open.Length, error.Offset);
        }

        private static string Repeat(string text, int times) => new StringBuilder(text.Length * times).Insert(0, text, times).ToString();

        // Texts as long as they may be, of what makes a careless reader slow (a search that begins again at each character) or deep (a call
        // for each bracket). Each takes well under a second; quadratic work would take minutes. On a thread with a small stack: a deep
        // recursion would end the test run here, as it would end the app.
        [Theory]
        [InlineData("", "[", "")]
        [InlineData("", "{", "")]
        [InlineData("", "(", "")]
        [InlineData("", "]", "")]
        [InlineData("db.a.find(", "[", "")]
        [InlineData("db.a.find(", "{a:", "")]
        [InlineData("db.a.find(", "[{a:", "")]
        [InlineData("db.a.find(", "ObjectId(", "")]
        [InlineData("db.a.find({a:", "new Date(", "")]
        [InlineData("db.a.find({a:", "-", "")]
        [InlineData("db.a.find({a:", "new ", "")]
        [InlineData("db.a.find({a:", "/[ ", "")]
        [InlineData("", "/[ ", "")]
        [InlineData("", "/", "")]
        [InlineData("", "/a\n", "")]
        [InlineData("", "/*", "")]
        [InlineData("", "/* */", "")]
        [InlineData("", "'", "")]
        [InlineData("", "\"\\", "")]
        [InlineData("", "'\n", "")]
        [InlineData("", "`", "")]
        [InlineData("", "\n", "")]
        [InlineData("", ";", "")]
        [InlineData("", "a\n", "")]
        [InlineData("db", ".", "")]
        [InlineData("db", ".a", "")]
        [InlineData("db", "\n.a", ".find()")]
        [InlineData("db.a.find()", ".limit(1)", "")]
        [InlineData("db.", "x", "()")]
        [InlineData("db.a.", "x", "()")]
        [InlineData("db.a.find({", "a:1,", "})")]
        [InlineData("db.a.find({a:", "9", "})")]
        [InlineData("db.a.find({a:0.", "9", "})")]
        [InlineData("db.a.find({a:0x", "F", "})")]
        [InlineData("db.a.find({a:1", "_0", "})")]
        [InlineData("db.a.find({a:NumberDecimal('", "9", "')})")]
        [InlineData("db.a.find({a:NumberLong('", "9", "')})")]
        [InlineData("db.a.find({a:ISODate('", "2", "')})")]
        [InlineData("db.a.find({a:/", "[/]", "/})")]
        [InlineData("db.a.find({a:/a/", "i", "})")]
        [InlineData("db.a.find({a:'", "\\u0041", "'})")]
        [InlineData("db.a.find({a:'\\u{", "0", "}'})")]
        [InlineData("db.a.find({a:BinData(0,'", "AAAA", "')})")]
        [InlineData("db.a.find({a:[", "1,", "]})")]
        [InlineData("db.a.find({a:[", "[],", "]})")]
        [InlineData("db.a.insertMany([", "{},", "])")]
        [InlineData("db.a.insertMany([", "{a:1},", "])")]
        [InlineData("db.a.aggregate(", "{},", ")")]
        public void A_hostile_text_costs_no_more_than_its_length(string before, string repeated, string after)
        {
            var times = (MongoScriptLimits.MaxScriptLength - before.Length - after.Length) / repeated.Length;
            var text = before + Repeat(repeated, times) + after;
            var clock = Stopwatch.StartNew();
            MongoScript? script = null;

            var thread = new Thread(() => script = MongoScript.Read(text), maxStackSize: 256 * 1024);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(20)));

            Assert.NotNull(script);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
        }

        [Fact]
        public void Many_fields_are_no_slower_than_many_values()
        {
            var text = new StringBuilder("db.a.insertOne({");
            for (var i = 0; text.Length < MongoScriptLimits.MaxScriptLength - 20; i++)
            {
                text.Append('k').Append(i).Append(":1,");
            }
            var clock = Stopwatch.StartNew();

            Assert.Null(MongoScript.Read(text.Append("})").ToString()).Failure);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
        }

        // Whatever the text is, it is read or refused with a place in it; no other exception comes out. The same texts in every run.
        [Fact]
        public void Broken_texts_are_refused_and_nothing_else()
        {
            string[] seeds =
            [
                "db.films.find({ year: { $gte: 2000, $lt: 2010 }, title: /^The \\/ [/]/i }, { title: 1 }).sort({ year: -1 }).limit(10)\n",
                "db.films.aggregate([{ $match: { a: null } }, { $group: { _id: '$a', n: { $sum: 1 } } }], { allowDiskUse: true });",
                "db[\"my films\"].updateOne({ _id: ObjectId('64a1b2c3d4e5f60718293a4b') }, { $set: { at: new Date('2020-01-02T10:00:00.5+02:00') } }, { upsert: true })\n",
                "// a comment\ndb.getCollection('a').insertMany([{ a: NumberLong('5'), b: -1.5e-3 }, { c: BinData(0, 'AQID'), d: UUID() }]) /* end */;",
                "db.a.insertOne({ $x: { $date: { $numberLong: '5' } }, \"\\u{1F600}\\x41\": [Timestamp(1, 2), MinKey, 0xFF, 5n, `a`] })\n"
            ];
            const string Marks = "{}[]()'\"`/\\.,;:-+*$0159enxu_\n\r \t#=>";
            var random = new Random(215);
            var read = 0;
            for (var i = 0; i < 30_000; i++)
            {
                var text = new StringBuilder(seeds[random.Next(seeds.Length)]);
                if (random.Next(2) == 0)
                {
                    text.Append(seeds[random.Next(seeds.Length)]);
                }
                for (var changes = random.Next(4); changes > 0; changes--)
                {
                    var at = random.Next(text.Length);
                    switch (random.Next(5))
                    {
                        case 0: text.Remove(at, 1); break;
                        case 1: text.Insert(at, Marks[random.Next(Marks.Length)]); break;
                        case 2: text[at] = Marks[random.Next(Marks.Length)]; break;
                        case 3: text.Remove(at, random.Next(text.Length - at)).Append(' '); break;
                        default: text[at] = (char)random.Next(char.MaxValue + 1); break;
                    }
                }

                var script = MongoScript.Read(text.ToString());

                if (script.Failure is { } failure)
                {
                    Assert.InRange(failure.Error.Offset ?? -1, 0, text.Length);
                    Assert.InRange(failure.Statement.Offset, 0, failure.Error.Offset!.Value);
                    Assert.NotEmpty(failure.Error.Message);
                }
                else
                {
                    read++;
                    // What was read can also be sent: the driver has rules of its own, for the names of fields and for half characters.
                    Assert.All(script.Statements.SelectMany(statement => Documents(statement.Command)), document => Assert.NotEmpty(document.ToBson()));
                }
            }
            // The test would show nothing if it broke everything, or nothing.
            Assert.InRange(read, 3_000, 27_000);
        }

        // The user's documents in the commands of the test above.
        private static IEnumerable<BsonDocument> Documents(MongoCommand command) => command switch
        {
            MongoFind find => [find.Filter, find.Projection ?? [], find.Sort ?? []],
            MongoAggregate aggregate => [.. aggregate.Pipeline, aggregate.Options],
            MongoUpdate update => [update.Filter, new BsonDocument("u", update.Update), update.Options],
            MongoInsertMany insert => insert.Documents,
            MongoInsertOne insert => [insert.Document],
            _ => []
        };
    }
}

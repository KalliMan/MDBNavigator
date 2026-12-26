using MongoDB.Bson;
using static MDBNavigator.Providers.MongoDb.Tests.MongoScriptTesting;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The literals and constructors. What mongosh 2.14 makes of each was tried on MongoDB 8.0; where we differ on purpose, it says so.
    // The expected values are MongoDB's canonical Extended JSON, read by the driver.
    public class MongoValueTests
    {
        private static BsonValue Canonical(string json) => BsonDocument.Parse($"{{ \"v\" : {json} }}")["v"];

        private static string IntOf(string number) => $"{{ \"$numberInt\" : \"{number}\" }}";
        private static string LongOf(string number) => $"{{ \"$numberLong\" : \"{number}\" }}";
        private static string DoubleOf(string number) => $"{{ \"$numberDouble\" : \"{number}\" }}";

        private static void Same(string expected, string literal)
        {
            var value = Value(literal);
            var wanted = Canonical(expected);
            Assert.Equal(wanted.BsonType, value.BsonType);
            Assert.Equal(wanted, value);
        }

        [Theory]
        [InlineData("1", "1")]
        [InlineData("0", "0")]
        [InlineData("-1", "-1")]
        [InlineData("- 1", "-1")]
        // JavaScript has one kind of number, so 1.0 is 1.
        [InlineData("1.0", "1")]
        [InlineData("5.", "5")]
        [InlineData("1e3", "1000")]
        [InlineData("1E+3", "1000")]
        [InlineData("2147483647", "2147483647")]
        [InlineData("-2147483648", "-2147483648")]
        [InlineData("0x10", "16")]
        [InlineData("0XfF", "255")]
        [InlineData("0o17", "15")]
        [InlineData("0b11", "3")]
        [InlineData("-0x10", "-16")]
        [InlineData("1_000", "1000")]
        [InlineData("0x7_F", "127")]
        [InlineData("1e-999", "0")]
        public void Whole_numbers_of_32_bits_are_ints(string literal, string expected) => Same(IntOf(expected), literal);

        [Theory]
        [InlineData("1.5", "1.5")]
        [InlineData(".5", "0.5")]
        [InlineData("-.5", "-0.5")]
        [InlineData("1.5e-3", "0.0015")]
        [InlineData("1_0.2_5", "10.25")]
        [InlineData("-0", "-0.0")]
        [InlineData("2147483648", "2147483648")]
        [InlineData("-2147483649", "-2147483649")]
        [InlineData("9007199254740992", "9007199254740992")]
        [InlineData("0xFFFFFFFF", "4294967295")]
        [InlineData("100000000000000000000", "1E20")]
        [InlineData("1e300", "1E300")]
        [InlineData("Infinity", "Infinity")]
        [InlineData("-Infinity", "-Infinity")]
        [InlineData("NaN", "NaN")]
        [InlineData("-NaN", "NaN")]
        public void Other_numbers_are_doubles(string literal, string expected) => Same(DoubleOf(expected), literal);

        [Fact]
        public void Minus_zero_keeps_its_sign() => Assert.True(double.IsNegative(Value("-0").AsDouble));

        // On purpose not as mongosh, which makes 9007199254740992 of it without a word.
        [Theory]
        [InlineData("9007199254740993")]
        [InlineData("-9007199254740993")]
        [InlineData("9223372036854775807")]
        public void A_whole_number_no_double_holds_is_a_long(string literal) => Same(LongOf(literal), literal);

        [Theory]
        [InlineData("5n", "5")]
        [InlineData("-5n", "-5")]
        [InlineData("9223372036854775807n", "9223372036854775807")]
        [InlineData("-9223372036854775808n", "-9223372036854775808")]
        public void A_BigInt_is_a_long(string literal, string expected) => Same(LongOf(expected), literal);

        [Theory]
        [InlineData("¦1e999", MongoNumbers.TooLarge)]
        [InlineData("¦100000000000000000001", MongoNumbers.TooLarge)]
        [InlineData("¦-100000000000000000001", MongoNumbers.TooLarge)]
        [InlineData("¦9223372036854775808n", MongoNumbers.TooLarge)]
        [InlineData("¦0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF", MongoNumbers.TooLarge)]
        // 8 in mongosh, as in very old JavaScript.
        [InlineData("¦010", MongoNumbers.LeadingZero)]
        [InlineData("¦00", MongoNumbers.LeadingZero)]
        [InlineData("¦0_1", MongoNumbers.LeadingZero)]
        [InlineData("¦1_", MongoNumbers.NotANumber)]
        [InlineData("¦1__0", MongoNumbers.NotANumber)]
        [InlineData("¦1_.5", MongoNumbers.NotANumber)]
        [InlineData("¦1e", MongoNumbers.NotANumber)]
        [InlineData("¦1e+", MongoNumbers.NotANumber)]
        [InlineData("¦1.2.3", MongoNumbers.NotANumber)]
        [InlineData("¦0x", MongoNumbers.NotANumber)]
        [InlineData("¦0xG", MongoNumbers.NotANumber)]
        [InlineData("¦0b2", MongoNumbers.NotANumber)]
        [InlineData("¦0o8", MongoNumbers.NotANumber)]
        [InlineData("¦1.5n", MongoNumbers.NotANumber)]
        [InlineData("¦12ab", MongoNumbers.NotANumber)]
        [InlineData("¦64a1b2c3d4e5f60718293a4b", MongoNumbers.NotANumber)]
        public void A_number_that_isn_t_one_is_refused(string literal, string message) => Assert.Equal(message, ValueError(literal).Message);

        [Theory]
        [InlineData("\"a\"", "a")]
        [InlineData("'a'", "a")]
        [InlineData("''", "")]
        [InlineData("'\"'", "\"")]
        [InlineData("\"it's\"", "it's")]
        [InlineData("'it\\'s'", "it's")]
        [InlineData("'a\\\\'", "a\\")]
        [InlineData("'\\n\\t\\r\\b\\f\\v'", "\n\t\r\b\f\v")]
        [InlineData("'\\0'", "\0")]
        [InlineData("'\\0a'", "\0a")]
        [InlineData("'\\x41\\x7a'", "Az")]
        [InlineData("'\\u0041'", "A")]
        [InlineData("'\\u{41}\\u{7a}'", "Az")]
        // Any other character after a backslash is itself, which surprises people who write a regular expression as a text.
        [InlineData("'\\d\\.'", "d.")]
        [InlineData("'a\\\nb'", "ab")]
        [InlineData("'a\\\r\nb'", "ab")]
        [InlineData("'${x} // /* ; '", "${x} // /* ; ")]
        [InlineData("'Ünïcödé'", "Ünïcödé")]
        public void Texts_are_read_as_JavaScript_does(string literal, string expected) => Assert.Equal(expected, Value(literal).AsString);

        [Fact]
        public void A_character_of_two_units_can_be_written_in_each_way()
        {
            var smile = char.ConvertFromUtf32(0x1F600);
            var backslash = '\\';

            Assert.Equal(smile, Value($"'{smile}'").AsString);
            Assert.Equal(smile, Value($"'{backslash}u{{1F600}}'").AsString);
            Assert.Equal(smile, Value($"'{backslash}uD83D{backslash}uDE00'").AsString);
        }

        [Theory]
        [InlineData("'ab¦\\x4'", MongoTexts.BadEscape)]
        [InlineData("'¦\\xZZ'", MongoTexts.BadEscape)]
        [InlineData("'¦\\x 1'", MongoTexts.BadEscape)]
        [InlineData("'¦\\u12'", MongoTexts.BadEscape)]
        [InlineData("'¦\\u{}'", MongoTexts.BadEscape)]
        [InlineData("'¦\\u{110000}'", MongoTexts.BadEscape)]
        [InlineData("'¦\\u{0000041}'", MongoTexts.BadEscape)]
        [InlineData("'¦\\u{41'", MongoTexts.BadEscape)]
        [InlineData("'¦\\101'", MongoTexts.OctalEscape)]
        [InlineData("'¦\\01'", MongoTexts.OctalEscape)]
        [InlineData("'¦\\9'", MongoTexts.OctalEscape)]
        [InlineData("¦'abc", MongoTokens.UnclosedText)]
        [InlineData("¦\"abc'", MongoTokens.UnclosedText)]
        [InlineData("¦'abc\n'", MongoTokens.UnclosedText)]
        [InlineData("¦'abc\\'", MongoTokens.UnclosedText)]
        [InlineData("¦`abc`", MongoTokens.TemplateText)]
        [InlineData("¦`abc", MongoTokens.TemplateText)]
        public void A_text_that_isn_t_one_is_refused(string literal, string message) => Assert.Equal(message, ValueError(literal).Message);

        [Fact]
        public void Half_a_character_is_refused_wherever_it_comes_from()
        {
            var (high, low, backslash) = ((char)0xD83D, (char)0xDE00, '\\');

            foreach (var half in new[] { $"{high}", $"{low}", $"{low}{high}", $"{high}a", $"{backslash}uD83D", $"{backslash}uDE00", $"{backslash}uDE00{backslash}uD83D" })
            {
                Assert.Equal(MongoTexts.HalfCharacter, ValueError($"¦'x{half}'").Message);
                Assert.Equal(MongoTexts.HalfCharacter, ArgumentsError($"({{ ¦'x{half}': 1 }})").Message);
            }
            Assert.Equal(MongoTexts.HalfCharacter, ValueError($"¦/x{high}/").Message);
        }

        [Theory]
        [InlineData("/a/", "a", "")]
        [InlineData("/^The .*$/i", "^The .*$", "i")]
        [InlineData("/a/smi", "a", "ims")]
        [InlineData("/a/u", "a", "")]
        [InlineData("/a\\/b/", "a/b", "")]
        [InlineData("/a\\\\\\/b/", "a\\\\/b", "")]
        [InlineData("/\\d+\\.\\s/", "\\d+\\.\\s", "")]
        [InlineData("/[/\\]/]/", "[/\\]/]", "")]
        [InlineData("new RegExp('^a', 'i')", "^a", "i")]
        [InlineData("RegExp('^a')", "^a", "")]
        [InlineData("RegExp('')", "", "")]
        public void Regular_expressions_keep_their_pattern(string literal, string pattern, string options)
            => Assert.Equal(new BsonRegularExpression(pattern, options), Value(literal));

        [Theory]
        [InlineData("/a/¦g", MongoTexts.BadFlags)]
        [InlineData("/a/¦x", MongoTexts.BadFlags)]
        [InlineData("/a/¦ii", MongoTexts.BadFlags)]
        [InlineData("RegExp('a', ¦'g')", MongoTexts.BadFlags)]
        [InlineData("RegExp(¦'a\\0', 'i')", MongoTexts.ZeroInPattern)]
        [InlineData("¦/abc", MongoTokens.UnclosedRegex)]
        [InlineData("¦/a[/]b", MongoTokens.UnclosedRegex)]
        [InlineData("¦/a\n/", MongoTokens.UnclosedRegex)]
        public void A_regular_expression_that_isn_t_one_is_refused(string literal, string message) => Assert.Equal(message, ValueError(literal).Message);

        [Theory]
        [InlineData("true", "true")]
        [InlineData("false", "false")]
        [InlineData("null", "null")]
        [InlineData("[]", "[]")]
        [InlineData("[1, 'a', [true], { b: null }]", "[1, 'a', [true], { b: null }]")]
        [InlineData("[1, 2, ]", "[1, 2]")]
        [InlineData("{}", "{}")]
        [InlineData("{ a: 1, 'b c': 2, \"d.e\": 3, $gt: 4, _f$: 5, 6: 6, true: 7, null: 8, in: 9, new: 10, ü: 11, }",
            "{ \"a\": 1, \"b c\": 2, \"d.e\": 3, \"$gt\": 4, \"_f$\": 5, \"6\": 6, \"true\": 7, \"null\": 8, \"in\": 9, \"new\": 10, \"ü\": 11 }")]
        [InlineData("{ '': 1 }", "{ \"\": 1 }")]
        [InlineData("/* a */ { // b\n a /* c */ : /* d */ 1 }", "{ \"a\": 1 }")]
        public void Documents_and_lists_nest(string literal, string expected) => Same(expected, literal);

        [Fact]
        public void Fields_keep_the_order_they_are_written_in()
            // mongosh, being JavaScript, would move 10 to the front.
            => Assert.Equal(["b", "10", "a", "__proto__"], Value("{ b: 1, 10: 2, a: 3, __proto__: 4 }").AsBsonDocument.Names);

        [Theory]
        [InlineData("[1 ¦2]", "\",\" or \"]\" is missing here.")]
        [InlineData("[¦, 1]", MongoValueReader.ValueExpected)]
        [InlineData("[1, ¦, 2]", MongoValueReader.ValueExpected)]
        [InlineData("{ a: ¦}", MongoValueReader.ValueExpected)]
        [InlineData("{ a: ¦, b: 1 }", MongoValueReader.ValueExpected)]
        [InlineData("{ ¦, a: 1 }", MongoValueReader.KeyExpected)]
        [InlineData("{ ¦: 1 }", MongoValueReader.KeyExpected)]
        [InlineData("{ a: 1 ¦b: 2 }", "\",\" or \"}\" is missing here.")]
        [InlineData("{ a: 1 ¦]", "\",\" or \"}\" is missing here.")]
        [InlineData("{ a: 1 ¦; b: 2 }", "\",\" or \"}\" is missing here.")]
        [InlineData("{ a ¦}", "\":\" and a value are missing here, after the name of the field \"a\".")]
        [InlineData("{ 'a' ¦1 }", "\":\" and a value are missing here, after the name of the field \"a\".")]
        [InlineData("{ a¦() { } }", MongoValueReader.FunctionValue)]
        [InlineData("{ ¦[a]: 1 }", MongoValueReader.ComputedKey)]
        [InlineData("{ ¦...a }", MongoValueReader.Spread)]
        [InlineData("[¦...a]", MongoValueReader.Spread)]
        [InlineData("{ ¦1.5: 1 }", "Put quotes around this name of a field.")]
        [InlineData("{ ¦007: 1 }", "Put quotes around this name of a field.")]
        [InlineData("{ ¦'a\\0b': 1 }", MongoValueReader.ZeroInKey)]
        [InlineData("{ a: 1, ¦'\\x61': 2 }", "The field \"a\" is there twice, and only one of them would count. "
            + "Two conditions on one field go into one document, as in { year: { $gte: 2000, $lt: 2010 } }.")]
        public void A_broken_document_or_list_names_the_place(string literal, string message) => Assert.Equal(message, ValueError(literal).Message);

        // The innermost bracket that is open, and not the end of the text.
        [Theory]
        [InlineData("(¦{ v: 1", "This \"{\" is never closed.")]
        [InlineData("({ v: ¦[1, 2", "This \"[\" is never closed.")]
        [InlineData("({ v: ¦[1, ", "This \"[\" is never closed.")]
        [InlineData("(¦{ v: ", "This \"{\" is never closed.")]
        [InlineData("(¦{ v", "This \"{\" is never closed.")]
        [InlineData("¦({ v: 1 }", "This \"(\" is never closed.")]
        [InlineData("({ v: ObjectId¦(", "This \"(\" is never closed.")]
        [InlineData("({ v: 1 ¦/* }) ", MongoTokens.UnclosedComment)]
        public void What_isn_t_closed_is_named_where_it_opens(string arguments, string message) => Assert.Equal(message, ArgumentsError(arguments).Message);

        // Everything that is JavaScript and no literal.
        [Theory]
        [InlineData("¦undefined", MongoValueReader.Undefined)]
        [InlineData("¦function () { return 1 }", MongoValueReader.FunctionValue)]
        [InlineData("¦async () => 1", MongoValueReader.FunctionValue)]
        [InlineData("¦() => 1", MongoValueReader.FunctionValue)]
        [InlineData("¦(1)", MongoValueReader.FunctionValue)]
        [InlineData("¦x => 1", MongoTokens.Calculation)]
        [InlineData("1 ¦+ 1", MongoTokens.Calculation)]
        [InlineData("1¦-1", MongoTokens.Calculation)]
        [InlineData("60 ¦* 60", MongoTokens.Calculation)]
        [InlineData("10 ¦/ 2", MongoTokens.Calculation)]
        [InlineData("10 ¦/ 2 / 5", MongoTokens.Calculation)]
        [InlineData("1 ¦< 2", MongoTokens.Calculation)]
        [InlineData("1 ¦? 2 : 3", MongoTokens.Calculation)]
        [InlineData("¦+1", MongoTokens.Calculation)]
        [InlineData("¦!true", MongoTokens.Calculation)]
        [InlineData("¦~1", MongoTokens.Calculation)]
        [InlineData("¦-'1'", MongoTokens.Calculation)]
        [InlineData("¦--1", MongoTokens.Calculation)]
        [InlineData("¦-NumberLong(1)", MongoTokens.Calculation)]
        [InlineData("'a'¦.length", MongoTokens.Calculation)]
        [InlineData("[1]¦[0]", MongoTokens.Calculation)]
        [InlineData("new Date()¦.getTime()", MongoTokens.Calculation)]
        [InlineData("¦Date.now()", MongoTokens.Calculation)]
        [InlineData("¦Math.PI", MongoTokens.Calculation)]
        [InlineData("¦db.a.findOne()", MongoTokens.Calculation)]
        [InlineData("¦Alien", "The name \"Alien\" stands for nothing here. A text needs quotes around it.")]
        [InlineData("¦this", "The name \"this\" stands for nothing here. A text needs quotes around it.")]
        [InlineData("¦#", MongoValueReader.ValueExpected)]
        [InlineData("¦\\u0041", MongoValueReader.ValueExpected)]
        public void Nothing_is_run_or_calculated(string literal, string message) => Assert.Equal(message, ValueError(literal).Message);
    }
}

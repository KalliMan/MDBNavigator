using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What the tests of the commands share.
    internal static class MongoScriptTesting
    {
        // Stands in a test's text right before the place of its error, and is taken out before the text is read.
        internal const char Here = '¦';

        // The arguments of a call, from its ( on.
        internal static List<MongoArgument> Arguments(string text) => new MongoValueReader(new MongoTokens(text, new MongoStatementPlace(0, text.Length, 1))).ReadArguments();

        internal static BsonValue Value(string literal) => Assert.Single(Arguments($"({{ v: {literal} }})")).Value["v"];

        // The error of arguments with one Here in them, after checking that this is its place.
        internal static MongoScriptException ArgumentsError(string marked)
        {
            var (text, offset) = WithoutHere(marked);
            var error = Assert.Throws<MongoScriptException>(() => Arguments(text));
            Assert.True(error.Offset == offset, $"{marked}: at {error.Offset} and not {offset}: {error.Message}");
            return error;
        }

        internal static MongoScriptException ValueError(string marked) => ArgumentsError($"({{ v: {marked} }})");

        private static (string Text, int Offset) WithoutHere(string marked)
        {
            var offset = marked.IndexOf(Here);
            Assert.True(offset >= 0 && offset == marked.LastIndexOf(Here), $"One place in: {marked}");
            return (marked.Remove(offset, 1), offset);
        }
    }
}

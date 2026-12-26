namespace MDBNavigator.Providers.MongoDb
{
    internal static class MongoScriptLimits
    {
        // Ten times what a saved query may hold. The values of a script are kept while it runs, and take up to about 80 bytes for a
        // character of text ("{},{},…"), so this also limits the memory of a run, to about 80 MB.
        internal const int MaxScriptLength = 1_000_000;

        // Every statement is announced to the browser, and has its line in the Messages tab.
        internal const int MaxStatements = 10_000;

        // Brackets inside brackets, those of the call included. The driver refuses to send more than 100 levels, and the command around the
        // value takes a few of them. It is also what keeps a hostile text from exhausting the stack: the reader of values calls itself.
        internal const int MaxDepth = 90;
    }
}

namespace MDBNavigator.Providers.MongoDb
{
    // Where one statement is in the script: from its first token to the end of its last one, without the comments around it and the ;.
    // Line: 1-based, counted as the editor counts lines (\n, \r\n, and \r alone).
    internal readonly record struct MongoStatementPlace(int Start, int End, int Line);

    // Splits a script into its statements. One ends
    // - at a ; outside brackets, texts and comments;
    // - at a line end where every bracket is closed, unless the next token carries it on: a ., a ( or a [, or a . was the last one. Between
    //   them there may be comments and empty lines. These are the places where JavaScript goes on with the line before, too.
    // A closing bracket too many doesn't count, so one mistake doesn't swallow the statements after it.
    internal static class MongoScriptSplitter
    {
        internal static IReadOnlyList<MongoStatementPlace> Split(string script)
        {
            var statements = new List<MongoStatementPlace>();
            var depth = 0;
            var start = -1;
            var line = 1;
            var countedTo = 0;
            var last = default(MongoToken);

            while (true)
            {
                var token = MongoLexer.Next(script, last.End, script.Length);
                var ends = token.Kind == MongoTokenKind.End
                    || (depth == 0 && (token.Is(';') || (token.AfterLineEnd && !GoesOn(last, token))));
                if (ends && start >= 0)
                {
                    line += LineEnds(script, countedTo, start);
                    countedTo = start;
                    statements.Add(new MongoStatementPlace(start, last.End, line));
                    start = -1;
                }
                if (token.Kind == MongoTokenKind.End)
                {
                    return statements;
                }
                if (start < 0 && !(depth == 0 && token.Is(';')))
                {
                    start = token.Start;
                }
                depth = token.Mark switch
                {
                    '(' or '[' or '{' => depth + 1,
                    ')' or ']' or '}' => Math.Max(0, depth - 1),
                    _ => depth
                };
                last = token;
            }
        }

        private static bool GoesOn(MongoToken last, MongoToken next)
            => next.Is('.') || next.Is('(') || next.Is('[') || last.Is('.');

        private static int LineEnds(string script, int from, int to)
        {
            var count = 0;
            for (var i = from; i < to; i++)
            {
                if (script[i] == '\n' || (script[i] == '\r' && (i + 1 == script.Length || script[i + 1] != '\n')))
                {
                    count++;
                }
            }
            return count;
        }
    }
}

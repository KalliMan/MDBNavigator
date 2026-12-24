namespace MDBNavigator.Providers.Sqlite
{
    // Checks the Edit Data tab's filter before it is put between WHERE ( and ). SQLite prepares one statement and leaves the rest of the text
    // alone, so a ; could at most cut the app's own ORDER BY and LIMIT off; a ) of its own could end the condition and add a UNION with the rows of
    // another table. Neither works when the brackets match and all quotes and comments are closed. The rules are SQLite's own (tokenize.c): no
    // escape in a quote but the doubled quote, and comments don't nest.
    internal static class SqliteFilter
    {
        internal const string SemicolonMessage = "The filter must be one condition, without a semicolon.";
        internal const string BracketsMessage = "The filter's brackets don't match, or a quote or a comment in it isn't closed.";
        internal const string OnlyCommentMessage = "The filter is only a comment. Write a condition, or leave the filter empty.";
        internal const string ZeroMessage = "The filter has a zero character (U+0000) in it.";
        internal const string ParameterMessage = "The filter has a parameter (?, :name, @name or $name) in it. Write the value itself.";

        // What is wrong with the filter, for the user; null when it can be used. filter: trimmed, not empty.
        internal static string? Problem(string filter)
        {
            if (filter.Contains('\0'))
            {
                return ZeroMessage;
            }
            var depth = 0;
            var hasCondition = false;
            for (var i = 0; i < filter.Length;)
            {
                var c = filter[i];
                var next = i + 1 < filter.Length ? filter[i + 1] : '\0';
                if (c == '-' && next == '-')
                {
                    // To the end of its line. The app puts its bracket on a line of its own.
                    var line = filter.IndexOf('\n', i);
                    i = line < 0 ? filter.Length : line + 1;
                    continue;
                }
                var end = c switch
                {
                    '/' when next == '*' => "*/",
                    '\'' or '"' or '`' => c.ToString(),
                    '[' => "]",
                    _ => null
                };
                var isComment = end == "*/";
                hasCondition |= !isComment && !char.IsWhiteSpace(c);
                if (end is not null)
                {
                    // A doubled quote is the end of one text and the start of the next, which comes to the same.
                    var close = filter.IndexOf(end, Math.Min(i + (isComment ? 2 : 1), filter.Length), StringComparison.Ordinal);
                    if (close < 0)
                    {
                        return BracketsMessage;
                    }
                    i = close + end.Length;
                    continue;
                }
                if (c == ';')
                {
                    return SemicolonMessage;
                }
                depth += c == '(' ? 1 : c == ')' ? -1 : 0;
                if (depth < 0)
                {
                    return BracketsMessage;
                }
                i++;
            }
            return depth != 0 ? BracketsMessage : hasCondition ? null : OnlyCommentMessage;
        }
    }
}

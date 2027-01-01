namespace MDBNavigator.Providers.Oracle
{
    // Checks the Edit Data tab's filter before it is put between WHERE ( and ). The driver sends one statement at a time, so a ; can't start
    // another one; but a filter whose brackets close more than they open could leave the brackets it stands in, and then go on with a UNION. Read
    // by the rules the server reads it with: '…', q'[…]', "…", -- to the end of the line, /* … */.
    internal static class OracleFilter
    {
        internal const string SemicolonMessage = "The filter must be one condition, without a semicolon.";
        internal const string BracketsMessage = "The filter's brackets don't match, or a quote or a comment in it isn't closed.";
        internal const string OnlyCommentMessage = "The filter is only a comment. Write a condition, or leave the filter empty.";
        internal const string NulMessage = "The filter has a character that can't be sent (NUL).";
        internal const string PlaceholderMessage = "In the filter, a name after a colon stands for a value, and this app doesn't ask for one. Write the value itself.";

        // What is wrong with the filter, for the user; null when it can be used. filter: trimmed, not empty.
        internal static string? Problem(string filter)
        {
            if (filter.Contains('\0'))
            {
                return NulMessage;
            }
            var depth = 0;
            var hasCondition = false;
            var i = 0;
            while (i < filter.Length)
            {
                var c = filter[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }
                if (At(filter, i, "--"))
                {
                    // At the end of the text it is closed by the line break that follows the filter.
                    i = filter.IndexOf('\n', i) is >= 0 and var line ? line + 1 : filter.Length;
                    continue;
                }
                if (At(filter, i, "/*"))
                {
                    i = After(filter, "*/", i + 2);
                    if (i < 0)
                    {
                        return BracketsMessage;
                    }
                    continue;
                }
                hasCondition = true;
                if (c is '\'' or '"')
                {
                    i = After(filter, c.ToString(), i + 1);
                    if (i < 0)
                    {
                        return BracketsMessage;
                    }
                }
                else if (OracleUnit.IsWordPart(c))
                {
                    var start = i;
                    while (i < filter.Length && OracleUnit.IsWordPart(filter[i]))
                    {
                        i++;
                    }
                    // q'[it's]': the character after the quote says where it ends; only a blank, a tab and a line break can't be one.
                    if (filter[start..i].ToUpperInvariant() is "Q" or "NQ" && At(filter, i, "'") && i + 1 < filter.Length && filter[i + 1] is not (' ' or '\t' or '\r' or '\n'))
                    {
                        var close = filter[i + 1] switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', var same => same };
                        i = After(filter, $"{close}'", i + 2);
                        if (i < 0)
                        {
                            return BracketsMessage;
                        }
                    }
                }
                else
                {
                    switch (c)
                    {
                        case ';':
                            return SemicolonMessage;
                        case '(':
                            depth++;
                            break;
                        case ')' when --depth < 0:
                            return BracketsMessage;
                        case ':' when i + 1 < filter.Length && (OracleUnit.IsWordPart(filter[i + 1]) || filter[i + 1] == '"'):
                            return PlaceholderMessage;
                    }
                    i++;
                }
            }
            return !hasCondition ? OnlyCommentMessage : depth == 0 ? null : BracketsMessage;
        }

        private static bool At(string text, int index, string what) => string.CompareOrdinal(text, index, what, 0, what.Length) == 0;

        // -1: it never comes.
        private static int After(string text, string end, int from)
            => from <= text.Length && text.IndexOf(end, from, StringComparison.Ordinal) is >= 0 and var at ? at + end.Length : -1;
    }
}

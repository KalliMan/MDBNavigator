namespace MDBNavigator.Providers.SqlServer
{
    // Checks the Edit Data tab's filter before it is put between WHERE ( and ). T-SQL needs no semicolon between two
    // statements, so refusing semicolons is not enough: "1 = 1) DELETE FROM t SELECT (1" would end the condition and
    // start a statement of its own. A text whose parentheses match, and whose strings, names and comments are closed, can't
    // leave the parentheses it is put in, and no statement can stand inside them: SQL Server refuses the whole batch then,
    // before anything runs. The rules are SqlServerScriptSplitter's, which were checked against the server.
    internal static class SqlServerFilter
    {
        // What is wrong with the filter, for the user; null when it can be used.
        internal static string? Problem(string filter)
        {
            var depth = 0;
            var i = 0;
            while (i < filter.Length)
            {
                var c = filter[i];
                var next = i + 1 < filter.Length ? filter[i + 1] : '\0';
                if (c == '-' && next == '-')
                {
                    while (i < filter.Length && filter[i] is not ('\n' or '\r'))
                    {
                        i++;
                    }
                }
                else if (c == '/' && next == '*')
                {
                    i = EndOfComment(filter, i);
                    if (i < 0)
                    {
                        return NotClosed;
                    }
                }
                else if (c is '\'' or '"' or '[')
                {
                    i = EndOfQuoted(filter, i, c == '[' ? ']' : c);
                    if (i < 0)
                    {
                        return NotClosed;
                    }
                }
                else if (c == ';')
                {
                    return "The filter must be one condition, without a semicolon.";
                }
                else if (c == '\0')
                {
                    return "The filter has a character that SQL Server can't read (NUL).";
                }
                else
                {
                    depth += c == '(' ? 1 : c == ')' ? -1 : 0;
                    if (depth < 0)
                    {
                        return NotMatching;
                    }
                    i++;
                }
            }
            if (depth != 0)
            {
                return NotMatching;
            }

            // OPENQUERY, OPENROWSET and OPENDATASOURCE send a text to another server, or read a file. What that text does there
            // isn't undone by our rollback. The splitter finds them outside strings, names and comments, with other words that
            // no condition can have.
            var word = SqlServerScriptSplitter.Split(filter).Select(batch => batch.NotForAnalyzeWord).FirstOrDefault(found => found is not null);
            return word is null ? null : $"The filter can't have {word} in it.";
        }

        private const string NotClosed = "The filter has a quote, a bracket or a comment that isn't closed.";
        private const string NotMatching = "The filter's parentheses don't match.";

        // The index after a /* comment; they nest in T-SQL. -1 when it isn't closed.
        private static int EndOfComment(string text, int start)
        {
            var depth = 0;
            for (var i = start; i + 1 < text.Length;)
            {
                if (text[i] == '/' && text[i + 1] == '*')
                {
                    depth++;
                    i += 2;
                }
                else if (text[i] == '*' && text[i + 1] == '/')
                {
                    depth--;
                    i += 2;
                    if (depth == 0)
                    {
                        return i;
                    }
                }
                else
                {
                    i++;
                }
            }
            return -1;
        }

        // The index after a '...' string, a "..." or a [...] name; a doubled closing character stands for itself. -1 when
        // it isn't closed.
        private static int EndOfQuoted(string text, int start, char close)
        {
            for (var i = start + 1; i < text.Length; i++)
            {
                if (text[i] != close)
                {
                    continue;
                }
                if (i + 1 < text.Length && text[i + 1] == close)
                {
                    i++;
                    continue;
                }
                return i + 1;
            }
            return -1;
        }
    }
}

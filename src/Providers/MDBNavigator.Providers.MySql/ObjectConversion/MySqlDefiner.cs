namespace MDBNavigator.Providers.MySql
{
    // Takes the DEFINER clause, a user name and a host, out of a definition that goes to the AI service. Only the clause in the header
    // counts, as the servers write it: behind CREATE, optionally OR REPLACE and ALGORITHM=<word>. DEFINER= anywhere else stays.
    internal static class MySqlDefiner
    {
        // What can stand in the header when there is no clause.
        private static readonly HashSet<string> WithoutClause = new(StringComparer.OrdinalIgnoreCase)
        {
            "PROCEDURE", "FUNCTION", "VIEW", "SQL", "AGGREGATE"
        };

        // Null when the clause, or the header in front of it, can't be read. Such a text must never be sent.
        internal static string? Remove(string text)
        {
            var i = 0;
            SkipBlanks(text, ref i);
            if (!Is(Word(text, ref i), "CREATE"))
            {
                return null;
            }
            SkipBlanks(text, ref i);
            var start = i;
            var word = Word(text, ref i);
            if (Is(word, "OR"))
            {
                SkipBlanks(text, ref i);
                if (!Is(Word(text, ref i), "REPLACE"))
                {
                    return null;
                }
                SkipBlanks(text, ref i);
                start = i;
                word = Word(text, ref i);
            }
            if (Is(word, "ALGORITHM"))
            {
                if (!Equals(text, ref i) || Word(text, ref i).Length == 0)
                {
                    return null;
                }
                SkipBlanks(text, ref i);
                start = i;
                word = Word(text, ref i);
            }
            if (!Is(word, "DEFINER"))
            {
                return WithoutClause.Contains(word) ? text : null;
            }

            // The servers write DEFINER=`user`@`host`, or with "" under ANSI_QUOTES; a role of MariaDB has no host.
            if (i >= text.Length || text[i] != '=')
            {
                return null;
            }
            i++;
            if (!Quoted(text, ref i))
            {
                return null;
            }
            if (i < text.Length && text[i] == '@')
            {
                i++;
                if (!Quoted(text, ref i))
                {
                    return null;
                }
            }
            if (i >= text.Length || !IsBlank(text[i]))
            {
                return null;
            }
            return text[..start] + text[(i + 1)..];
        }

        private static bool Is(string word, string expected) => string.Equals(word, expected, StringComparison.OrdinalIgnoreCase);

        private static bool IsBlank(char c) => c is ' ' or (>= '\t' and <= '\r');

        private static void SkipBlanks(string text, ref int i)
        {
            while (i < text.Length && IsBlank(text[i]))
            {
                i++;
            }
        }

        private static string Word(string text, ref int i)
        {
            var start = i;
            while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }
            return text[start..i];
        }

        private static bool Equals(string text, ref int i)
        {
            SkipBlanks(text, ref i);
            if (i >= text.Length || text[i] != '=')
            {
                return false;
            }
            i++;
            SkipBlanks(text, ref i);
            return true;
        }

        // A name in ` or ", in which the quote is doubled.
        private static bool Quoted(string text, ref int i)
        {
            if (i >= text.Length || text[i] is not ('`' or '"'))
            {
                return false;
            }
            var quote = text[i];
            for (i++; i < text.Length; i++)
            {
                if (text[i] != quote)
                {
                    continue;
                }
                if (i + 1 < text.Length && text[i + 1] == quote)
                {
                    i++;
                    continue;
                }
                i++;
                return true;
            }
            return false;
        }
    }
}

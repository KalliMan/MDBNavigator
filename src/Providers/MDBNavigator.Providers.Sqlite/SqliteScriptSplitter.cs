using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.Sqlite
{
    // One statement of a script.
    // Text: as written, from its first character to just before its ending semicolon, trimmed. Comments stay in.
    // Line: 1-based line, in the script, of its first character that is neither white space nor comment.
    // Offset: 0-based index in the script of Text's first character.
    // FirstWord: upper-cased; empty when it doesn't begin with a word.
    internal sealed record SqliteStatement(string Text, int Line, int Offset, string FirstWord);

    // Splits a script where SQLite's own sqlite3_complete says that a statement ends: at a semicolon outside strings, quoted names and
    // comments, and for a CREATE TRIGGER at the "END;" after the last semicolon of its body. The states and the table are SQLite's
    // (complete.c), written again here because calling it after each semicolon would read a long statement again and again.
    // SqliteScriptSplitterTests compares the two.
    internal static class SqliteScriptSplitter
    {
        internal const string ZeroCharacter = "The script has a zero character (U+0000) in it. SQLite would ignore everything after it.";

        private enum Token { Semicolon, Other, Explain, Create, Temp, Trigger, End }

        private const int Start = 1;

        // SQLite's. A no-break space, for example, isn't white space to it, and "nothing but white space" would not be nothing.
        private static readonly char[] WhiteSpace = [' ', '\t', '\n', '\r', '\f'];

        private const char ByteOrderMark = (char)0xFEFF;

        // The next state, by state and token. White space and comments change nothing.
        private static readonly byte[][] Next =
        [
            //                  ;  other explain create temp trigger end
            /* 0 nothing   */ [ 1, 2, 3, 4, 2, 2, 2 ],
            /* 1 start     */ [ 1, 2, 3, 4, 2, 2, 2 ],
            /* 2 normal    */ [ 1, 2, 2, 2, 2, 2, 2 ],
            /* 3 explain   */ [ 1, 3, 2, 4, 2, 2, 2 ],
            /* 4 create    */ [ 1, 2, 2, 2, 4, 5, 2 ],
            /* 5 trigger   */ [ 6, 5, 5, 5, 5, 5, 5 ],
            /* 6 semicolon */ [ 6, 5, 5, 5, 5, 5, 7 ],
            /* 7 end       */ [ 1, 5, 5, 5, 5, 5, 5 ],
        ];

        public static IReadOnlyList<SqliteStatement> Split(string script)
        {
            if (script.Contains('\0'))
            {
                throw new InvalidScriptException(ZeroCharacter);
            }

            var statements = new List<SqliteStatement>();
            var state = 0;
            var line = 1;
            var textStart = -1;     // the first character that isn't white space; comments count
            var firstLine = 0;      // the line of the first token; 0: none yet
            var firstWord = "";

            void EndStatement(int end)
            {
                if (firstLine != 0)
                {
                    statements.Add(new SqliteStatement(script[textStart..end].TrimEnd(WhiteSpace), firstLine, textStart, firstWord));
                }
                textStart = -1;
                firstLine = 0;
                firstWord = "";
            }

            for (var i = 0; i < script.Length;)
            {
                var c = script[i];
                // An editor leaves a byte order mark at the start of a file. SQLite skips it wherever a word could begin; inside a word it belongs
                // to the word.
                if (WhiteSpace.Contains(c) || c == ByteOrderMark)
                {
                    line += c == '\n' ? 1 : 0;
                    i++;
                    continue;
                }

                var start = i;
                var startLine = line;
                var token = Token.Other;
                var isComment = false;
                switch (c)
                {
                    case ';':
                        token = Token.Semicolon;
                        i++;
                        break;
                    case '/' when At(script, i + 1) == '*':
                        isComment = true;
                        i = After(script, "*/", i + 2);
                        break;
                    case '-' when At(script, i + 1) == '-':
                        isComment = true;
                        i = After(script, "\n", i + 2);
                        break;
                    case '[':
                        i = After(script, "]", i + 1);
                        break;
                    // A doubled quote is the end of one string and the start of the next, which comes to the same.
                    case '\'' or '"' or '`':
                        i = After(script, c.ToString(), i + 1);
                        break;
                    default:
                        i++;
                        if (IsWordCharacter(c))
                        {
                            while (IsWordCharacter(At(script, i)))
                            {
                                i++;
                            }
                            token = TokenOf(script.AsSpan(start, i - start));
                        }
                        break;
                }
                line += script.AsSpan(start, i - start).Count('\n');

                if (textStart < 0 && token != Token.Semicolon)
                {
                    textStart = start;
                }
                if (isComment)
                {
                    continue;
                }
                state = Next[state][(int)token];
                if (token == Token.Semicolon && state == Start)
                {
                    EndStatement(start);
                }
                else if (firstLine == 0)
                {
                    firstLine = startLine;
                    firstWord = IsWordCharacter(c) ? script[start..i].ToUpperInvariant() : "";
                }
            }
            EndStatement(script.Length);
            return statements;
        }

        private static char At(string script, int index) => index < script.Length ? script[index] : '\0';

        // The index after the next `end`, or the script's end: what is never closed goes on to there.
        private static int After(string script, string end, int from)
        {
            var found = from >= script.Length ? -1 : script.IndexOf(end, from, StringComparison.Ordinal);
            return found < 0 ? script.Length : found + end.Length;
        }

        // SQLite's own: everything beyond ASCII is part of a word.
        internal static bool IsWordCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c >= 0x80;

        private static Token TokenOf(ReadOnlySpan<char> word)
            => Is(word, "explain") ? Token.Explain
                : Is(word, "create") ? Token.Create
                : Is(word, "temp") || Is(word, "temporary") ? Token.Temp
                : Is(word, "trigger") ? Token.Trigger
                : Is(word, "end") ? Token.End
                : Token.Other;

        private static bool Is(ReadOnlySpan<char> word, string keyword) => word.Equals(keyword, StringComparison.OrdinalIgnoreCase);
    }
}

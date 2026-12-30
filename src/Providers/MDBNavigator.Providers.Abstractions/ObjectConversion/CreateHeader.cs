namespace MDBNavigator.Providers.Abstractions.ObjectConversion
{
    // How a server reads the start of a statement. QuoteCharacters: what can open a quoted name; '[' is closed by ']'.
    public sealed record CreateHeaderSyntax(string QuoteCharacters, bool HashComments, bool NestedComments, bool ConditionalComments);

    // The start of a CREATE statement: CREATE [OR REPLACE] PROCEDURE|FUNCTION|VIEW <name>, in any case, with blanks and comments
    // between the words. For PostgreSQL, MySQL, MariaDB and SQLite (SQL Server reads its own).
    // VerbStart: where CREATE begins. NameEnd: behind the last part of the name.
    public sealed record CreateHeader(int VerbStart, ObjectKind Kind, int NameEnd)
    {
        private const int MaxNameParts = 3;

        // Null for anything else, which the app then doesn't create: IF NOT EXISTS, TEMP, MATERIALIZED, RECURSIVE, DEFINER=,
        // ALGORITHM=, SQL SECURITY, a name that is cut off.
        public static CreateHeader? Read(string text, CreateHeaderSyntax syntax)
        {
            var i = 0;
            if (!SkipTrivia(text, ref i, syntax))
            {
                return null;
            }
            var verbStart = i;
            if (Word(text, ref i) != "CREATE" || !SkipTrivia(text, ref i, syntax))
            {
                return null;
            }
            var word = Word(text, ref i);
            if (word == "OR")
            {
                if (!SkipTrivia(text, ref i, syntax) || Word(text, ref i) != "REPLACE" || !SkipTrivia(text, ref i, syntax))
                {
                    return null;
                }
                word = Word(text, ref i);
            }
            ObjectKind? kind = word switch
            {
                "PROCEDURE" => ObjectKind.Procedure,
                "FUNCTION" => ObjectKind.Function,
                "VIEW" => ObjectKind.View,
                _ => null
            };
            if (kind is null || !SkipTrivia(text, ref i, syntax))
            {
                return null;
            }

            var nameEnd = 0;
            for (var part = 1; ; part++)
            {
                var start = i;
                if (!NamePart(text, ref i, syntax))
                {
                    return null;
                }
                nameEnd = i;
                var isIf = part == 1 && string.Equals(text[start..i], "IF", StringComparison.OrdinalIgnoreCase);
                if (!SkipTrivia(text, ref i, syntax))
                {
                    return null;
                }
                var after = i;
                // IF NOT EXISTS reads like a name called IF.
                if (isIf && Word(text, ref after) == "NOT")
                {
                    return null;
                }
                if (i >= text.Length || text[i] != '.')
                {
                    break;
                }
                i++;
                if (part == MaxNameParts || !SkipTrivia(text, ref i, syntax))
                {
                    return null;
                }
            }
            return new CreateHeader(verbStart, kind.Value, nameEnd);
        }

        // The statement with the given name in place of its own, and without OR REPLACE.
        public string Named(string text, string qualifiedName)
            => (text[..VerbStart] + "CREATE " + Kind.ToString().ToUpperInvariant() + " " + qualifiedName + text[NameEnd..]).Trim(' ', '\t', '\n', '\v', '\f', '\r');

        private static bool IsBlank(char c) => c is ' ' or (>= '\t' and <= '\r');

        // Letters, digits, _, $ and everything from U+0080 up.
        private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || (c >= (char)0x80 && !char.IsWhiteSpace(c));

        // The next word in upper case; null when what comes next isn't a plain word.
        private static string? Word(string text, ref int i)
        {
            var start = i;
            while (i < text.Length && IsNameChar(text[i]))
            {
                i++;
            }
            return i > start ? text[start..i].ToUpperInvariant() : null;
        }

        private static bool NamePart(string text, ref int i, CreateHeaderSyntax syntax)
        {
            if (i >= text.Length)
            {
                return false;
            }
            var quote = text[i];
            if (!syntax.QuoteCharacters.Contains(quote))
            {
                return Word(text, ref i) is not null;
            }
            var close = quote == '[' ? ']' : quote;
            var content = i + 1;
            for (i = content; i < text.Length; i++)
            {
                if (text[i] != close)
                {
                    continue;
                }
                // A closing quote that is doubled stands for itself; SQLite's [ ] has no such thing.
                if (close != ']' && i + 1 < text.Length && text[i + 1] == close)
                {
                    i++;
                    continue;
                }
                var isEmpty = i == content;
                i++;
                return !isEmpty;
            }
            return false;
        }

        // Blanks and comments. False for a comment that isn't closed, and for one whose content the server runs.
        private static bool SkipTrivia(string text, ref int i, CreateHeaderSyntax syntax)
        {
            while (i < text.Length)
            {
                var c = text[i];
                var next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (IsBlank(c))
                {
                    i++;
                }
                // MySQL takes -- for a comment only before a blank or a control character.
                else if ((c == '-' && next == '-' && (!syntax.HashComments || i + 2 >= text.Length || text[i + 2] <= ' '))
                    || (c == '#' && syntax.HashComments))
                {
                    while (i < text.Length && text[i] != '\n' && !(text[i] == '\r' && syntax.NestedComments))
                    {
                        i++;
                    }
                }
                else if (c == '/' && next == '*')
                {
                    if (syntax.ConditionalComments && (text.AsSpan(i + 2).StartsWith("!") || text.AsSpan(i + 2).StartsWith("M!")))
                    {
                        return false;
                    }
                    var depth = 1;
                    i += 2;
                    while (depth > 0)
                    {
                        if (i + 1 >= text.Length)
                        {
                            return false;
                        }
                        if (text[i] == '*' && text[i + 1] == '/')
                        {
                            depth--;
                            i += 2;
                        }
                        else if (syntax.NestedComments && text[i] == '/' && text[i + 1] == '*')
                        {
                            depth++;
                            i += 2;
                        }
                        else
                        {
                            i++;
                        }
                    }
                }
                else
                {
                    break;
                }
            }
            return true;
        }
    }
}

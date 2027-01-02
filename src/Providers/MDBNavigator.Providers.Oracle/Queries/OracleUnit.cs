namespace MDBNavigator.Providers.Oracle
{
    // The object that a CREATE makes or an ALTER ... COMPILE compiles, for its mistakes in ALL_ERRORS (OracleCompileErrors).
    // Kind: in words, "package body". Types: Oracle's names for it. Owner: null when the statement names none.
    // SourceStart: where in the statement the text begins whose lines and columns the server counts; -1 when that isn't in the statement.
    internal sealed record OracleUnit(string Kind, IReadOnlyList<string> Types, string? Owner, string Name, int SourceStart, bool IsCreate)
    {
        private static readonly HashSet<string> Kinds = ["PROCEDURE", "FUNCTION", "PACKAGE", "TRIGGER", "TYPE", "VIEW"];
        private static readonly HashSet<string> BeforeKind = ["OR", "REPLACE", "EDITIONABLE", "NONEDITIONABLE", "EDITIONING", "FORCE", "NO", "NOFORCE"];

        // Null for anything else, and for what this small reader doesn't know: the server's own warning is then all there is.
        internal static OracleUnit? Read(string text)
        {
            var tokens = Tokens(text).GetEnumerator();
            if (!tokens.MoveNext() || !(tokens.Current.Is("CREATE") || tokens.Current.Is("ALTER")))
            {
                return null;
            }
            var isCreate = tokens.Current.Is("CREATE");
            while (tokens.MoveNext() && !tokens.Current.IsQuoted && BeforeKind.Contains(tokens.Current.Text))
            {
            }
            if (tokens.Current.IsQuoted || !Kinds.Contains(tokens.Current.Text))
            {
                return null;
            }
            var type = tokens.Current.Text;
            var start = tokens.Current.Index;
            if (!tokens.MoveNext())
            {
                return null;
            }
            if (isCreate && type is "PACKAGE" or "TYPE" && tokens.Current.Is("BODY"))
            {
                type += " BODY";
                tokens.MoveNext();
            }
            // Since 23; an older server takes IF for the name, and then nothing is found under the other one.
            if (tokens.Current.Is("IF"))
            {
                tokens.MoveNext();
                tokens.MoveNext();
                tokens.MoveNext();
            }
            string? owner = null;
            var name = tokens.Current;
            var more = tokens.MoveNext();
            if (more && tokens.Current.Is("."))
            {
                owner = name.Text;
                if (!tokens.MoveNext())
                {
                    return null;
                }
                name = tokens.Current;
                more = tokens.MoveNext();
            }
            // ALTER can compile both parts at once.
            IReadOnlyList<string> types = isCreate || type is not ("PACKAGE" or "TYPE") ? [type] : [type, $"{type} BODY"];
            if (!isCreate || type == "VIEW")
            {
                start = -1;
            }
            else if (type == "TRIGGER")
            {
                start = more ? TriggerBody(tokens) : -1;
            }
            return new OracleUnit(type.ToLowerInvariant(), types, owner, name.Text, start, isCreate);
        }

        // The server counts a trigger's lines from the first word of its body, and the others' from the word for their kind (tried).
        private static int TriggerBody(IEnumerator<Token> tokens)
        {
            var depth = 0;
            do
            {
                var token = tokens.Current;
                depth += token.Is("(") ? 1 : token.Is(")") ? -1 : 0;
                if (depth == 0 && (token.Is("DECLARE") || token.Is("BEGIN") || token.Is("COMPOUND")))
                {
                    return token.Index;
                }
            }
            while (tokens.MoveNext());
            return -1;
        }

        // Text: a word in capitals, as Oracle keeps a name without quotes; a quoted name as it is; or one other character.
        internal readonly record struct Token(string Text, int Index, bool IsQuoted)
        {
            internal bool Is(string text) => !IsQuoted && Text == text;
        }

        // Without blanks, comments and texts.
        internal static IEnumerable<Token> Tokens(string text)
        {
            var i = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                }
                else if (string.CompareOrdinal(text, i, "--", 0, 2) == 0)
                {
                    i = After(text, "\n", i);
                }
                else if (string.CompareOrdinal(text, i, "/*", 0, 2) == 0)
                {
                    i = After(text, "*/", i + 2);
                }
                else if (c == '\'')
                {
                    i = After(text, "'", i + 1);
                }
                else if (c == '"')
                {
                    var end = After(text, "\"", i + 1);
                    yield return new Token(text[(i + 1)..Math.Max(end - 1, i + 1)], i, true);
                    i = end;
                }
                else if (IsWordPart(c))
                {
                    var start = i;
                    while (i < text.Length && IsWordPart(text[i]))
                    {
                        i++;
                    }
                    var word = text[start..i].ToUpperInvariant();
                    // q'[it's]': the character after the quote says where it ends; only a blank, a tab and a line break can't be one.
                    if (word is "Q" or "NQ" && i + 1 < text.Length && text[i] == '\'' && text[i + 1] is not (' ' or '\t' or '\r' or '\n'))
                    {
                        var close = text[i + 1] switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', var same => same };
                        i = After(text, $"{close}'", i + 2);
                    }
                    else
                    {
                        yield return new Token(word, start, false);
                    }
                }
                else
                {
                    yield return new Token(c.ToString(), i++, false);
                }
            }
        }

        internal static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#';

        private static int After(string text, string end, int from)
            => from <= text.Length && text.IndexOf(end, from, StringComparison.Ordinal) is >= 0 and var at ? at + end.Length : text.Length;
    }
}

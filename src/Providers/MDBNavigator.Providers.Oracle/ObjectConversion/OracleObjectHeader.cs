using System.Text;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.Oracle
{
    // The start of a CREATE of Oracle: CREATE [OR REPLACE] [EDITIONABLE | NONEDITIONABLE] PROCEDURE|FUNCTION|VIEW [schema.]name. By OracleUnit's tokens and not by
    // CreateHeader, because a name can have a # here. Name: as Oracle keeps it.
    internal sealed record OracleObjectHeader(ObjectKind Kind, string? Schema, string Name, bool IsNonEditionable, int VerbStart, int NameEnd)
    {
        // Null for anything else, which the app then doesn't create: IF NOT EXISTS, FORCE (makes a view that doesn't work), EDITIONING, MATERIALIZED.
        internal static OracleObjectHeader? Read(string text)
        {
            var tokens = OracleUnit.Tokens(text).Take(12).ToList();
            var i = 0;
            bool Is(string word) => i < tokens.Count && tokens[i].Is(word);
            bool Skip(string word)
            {
                var isThere = Is(word);
                i += isThere ? 1 : 0;
                return isThere;
            }
            if (!Skip("CREATE") || Skip("OR") && !Skip("REPLACE"))
            {
                return null;
            }
            var isNonEditionable = !Skip("EDITIONABLE") && Skip("NONEDITIONABLE");
            ObjectKind? kind = Skip("PROCEDURE") ? ObjectKind.Procedure : Skip("FUNCTION") ? ObjectKind.Function : Skip("VIEW") ? ObjectKind.View : null;
            if (kind is null || NameAt(tokens, i) is not { } name)
            {
                return null;
            }
            i++;
            string? schema = null;
            if (name.Is("IF") && Is("NOT"))
            {
                return null;
            }
            if (Skip("."))
            {
                if (NameAt(tokens, i) is not { } second)
                {
                    return null;
                }
                (schema, name) = (name.Text, second);
                i++;
            }
            var end = name.Index + name.Text.Length + (name.IsQuoted ? 2 : 0);
            // A third part, a database link, or a doubled quote inside the name: it goes on, and with only its start replaced the object would get another
            // name or land in another schema.
            if (Is(".") || Is("@") || name.IsQuoted && i < tokens.Count && tokens[i].IsQuoted && tokens[i].Index == end)
            {
                return null;
            }
            return new OracleObjectHeader(kind.Value, schema, name.Text, isNonEditionable, tokens[0].Index, end);
        }

        private static OracleUnit.Token? NameAt(List<OracleUnit.Token> tokens, int i)
            => i < tokens.Count && tokens[i] is { Text.Length: > 0 } token && (token.IsQuoted || OracleUnit.IsWordPart(token.Text[0])) ? token : null;

        // The statement with this name in place of its own, and with these words between CREATE and its kind ("OR REPLACE "). A routine says its name again at its
        // end, where another one is an error, and when it calls itself or names a variable of its own (F.X): those change with it. But when the name also stands
        // alone somewhere, it is something else there, such as a table's alias or a variable, and F.X or F(1) can mean that one: then only the end changes.
        internal string Named(string text, string name, string words = "")
        {
            var written = OracleIdentifier.Write(name);
            var result = new StringBuilder(text, 0, VerbStart, text.Length + 64).Append("CREATE ").Append(words).Append(Kind.ToString().ToUpperInvariant()).Append(' ').Append(written);
            var from = NameEnd;
            if (Kind != ObjectKind.View && name != Name)
            {
                var (tokens, places) = Places(text);
                var isOnlySelf = places.TrueForAll(i => tokens[i - 1].Is(".") || IsLast(tokens, i) || IsSelf(tokens, i));
                foreach (var i in places.Where(i => !tokens[i - 1].Is(".")))
                {
                    if (isOnlySelf || IsLast(tokens, i))
                    {
                        result.Append(text, from, tokens[i].Index - from).Append(written);
                        from = tokens[i].Index + tokens[i].Text.Length + (tokens[i].IsQuoted ? 2 : 0);
                    }
                }
            }
            return result.Append(text, from, text.Length - from).ToString().Trim();
        }

        // Whether Named leaves the old name in places where it can mean the routine: alone, or behind its schema. There it would call another routine of that name.
        internal bool KeepsItsName(string text, string targetSchema)
        {
            if (Kind == ObjectKind.View)
            {
                return false;
            }
            var (tokens, places) = Places(text);
            return places.Exists(i => tokens[i - 1].Is(".") ? i > 1 && (tokens[i - 2].Text == targetSchema || tokens[i - 2].Text == Schema) : !IsLast(tokens, i) && !IsSelf(tokens, i));
        }

        // Where the name stands again, as places in the tokens behind the one of the header.
        private (List<OracleUnit.Token> Tokens, List<int> Places) Places(string text)
        {
            var tokens = OracleUnit.Tokens(text).Where(token => token.Index >= NameEnd).ToList();
            return (tokens, Enumerable.Range(0, tokens.Count).Skip(1).Where(i => tokens[i].Text == Name).ToList());
        }

        // Behind the END of the routine.
        private static bool IsLast(List<OracleUnit.Token> tokens, int i) => tokens[i - 1].Is("END") && tokens.Skip(i + 1).All(token => token.Is(";"));

        // It calls itself, or names something of its own.
        private static bool IsSelf(List<OracleUnit.Token> tokens, int i) => i + 1 < tokens.Count && (tokens[i + 1].Is("(") || tokens[i + 1].Is("."));
    }
}

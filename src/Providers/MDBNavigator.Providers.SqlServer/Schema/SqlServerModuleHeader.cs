using MDBNavigator.Providers.Abstractions.ObjectConversion;
using System.Text;

namespace MDBNavigator.Providers.SqlServer
{
    // The start of a batch that creates or alters a procedure, function, trigger or view: CREATE [OR ALTER] or ALTER, then
    // PROC, PROCEDURE, FUNCTION, TRIGGER or VIEW, then a name of one to three parts. T-SQL requires such a statement to be
    // the whole batch, so sys.sql_modules keeps exactly this text (comments before CREATE included).
    // VerbEnd: the index after CREATE. IsPlainCreate: CREATE without OR ALTER.
    // NameStart, NameEnd: where the whole name is in the text, all its parts. Schema: the part before the last, or null
    // (empty for ".p"). Name: the last part. Both unquoted ("My Proc] x" for [dbo].[My Proc]] x]).
    // Kind: what is made; null for a trigger.
    internal sealed record SqlServerModuleHeader(int VerbEnd, bool IsPlainCreate, int NameStart, int NameEnd, string? Schema, string Name, ObjectKind? Kind)
    {
        private static readonly HashSet<string> ModuleKinds = new(StringComparer.Ordinal) { "PROC", "PROCEDURE", "FUNCTION", "TRIGGER", "VIEW" };

        // null for any other batch, and for a name that is cut off. Comments and blanks may stand between the words, as in the
        // script splitter; before the first one also semicolons.
        internal static SqlServerModuleHeader? Read(string text)
        {
            var i = 0;
            SkipTrivia(text, ref i);
            while (i < text.Length && text[i] == ';')
            {
                i++;
                SkipTrivia(text, ref i);
            }
            var word = NextWord(text, ref i);
            var verbEnd = i;
            var isPlainCreate = word == "CREATE";
            if (word == "CREATE")
            {
                word = NextWord(text, ref i);
                if (word == "OR")
                {
                    if (NextWord(text, ref i) != "ALTER")
                    {
                        return null;
                    }
                    isPlainCreate = false;
                    word = NextWord(text, ref i);
                }
            }
            else if (word == "ALTER")
            {
                word = NextWord(text, ref i);
            }
            else
            {
                return null;
            }
            if (word is null || !ModuleKinds.Contains(word))
            {
                return null;
            }
            ObjectKind? kind = word switch
            {
                "PROC" or "PROCEDURE" => ObjectKind.Procedure,
                "FUNCTION" => ObjectKind.Function,
                "VIEW" => ObjectKind.View,
                _ => null
            };

            SkipTrivia(text, ref i);
            var nameStart = i;
            string? previous = null;
            while (true)
            {
                // An empty part is valid before a dot (CREATE PROCEDURE .p: the login's default schema).
                var part = i < text.Length && text[i] == '.' ? "" : NamePart(text, ref i);
                if (part is null)
                {
                    return null;
                }
                var nameEnd = i;
                SkipTrivia(text, ref i);
                if (i < text.Length && text[i] == '.')
                {
                    i++;
                    SkipTrivia(text, ref i);
                    previous = part;
                    continue;
                }
                return new SqlServerModuleHeader(verbEnd, isPlainCreate, nameStart, nameEnd, previous, part, kind);
            }
        }

        // Whether the module says EXECUTE AS SELF (or EXEC AS SELF) in the options between its name and the AS that starts its
        // body. SQL Server resolves SELF to whoever runs the CREATE or ALTER, and keeps only that user (sys.sql_modules'
        // execute_as_principal_id is the same for SELF and for a named user), so the stored text is the one place that tells
        // them apart. Comments, 'strings', [names] and "names" are skipped, and so is everything in parentheses (parameter
        // lists, a returned table's columns), so a word there counts for nothing. False for a text whose header isn't read.
        internal static bool ExecutesAsSelf(string text)
        {
            if (Read(text) is not { } header)
            {
                return false;
            }
            var i = header.NameEnd;
            var depth = 0;
            var sawExecute = false;
            var sawExecuteAs = false;
            while (true)
            {
                SkipTrivia(text, ref i);
                if (i >= text.Length)
                {
                    return false;
                }
                var c = text[i];
                if (IsNameChar(c))
                {
                    var start = i;
                    while (i < text.Length && IsNameChar(text[i]))
                    {
                        i++;
                    }
                    if (depth > 0)
                    {
                        continue;
                    }
                    var word = text[start..i].ToUpperInvariant();
                    if (sawExecuteAs)
                    {
                        return word == "SELF";
                    }
                    if (sawExecute && word == "AS")
                    {
                        sawExecuteAs = true;
                        continue;
                    }
                    sawExecute = word is "EXECUTE" or "EXEC";
                    if (word == "AS")
                    {
                        // The body starts here.
                        return false;
                    }
                    continue;
                }
                // Anything else ends an EXECUTE AS that isn't followed by a word (EXECUTE AS 'user').
                sawExecute = false;
                sawExecuteAs = false;
                if (c == '\'')
                {
                    i++;
                    while (i < text.Length)
                    {
                        if (text[i] == '\'' && !(i + 1 < text.Length && text[i + 1] == '\''))
                        {
                            break;
                        }
                        i += text[i] == '\'' ? 2 : 1;
                    }
                    i++;
                }
                else if (c is '[' or '"')
                {
                    NamePart(text, ref i);
                }
                else
                {
                    depth = c == '(' ? depth + 1 : c == ')' ? Math.Max(0, depth - 1) : depth;
                    i++;
                }
            }
        }

        // The next keyword, upper case, after comments and blanks; null when what comes next isn't a plain word
        // (a name, a number, a word that runs on into digits).
        private static string? NextWord(string text, ref int i)
        {
            SkipTrivia(text, ref i);
            var start = i;
            while (i < text.Length && char.IsAsciiLetter(text[i]))
            {
                i++;
            }
            if (i == start || (i < text.Length && IsNameChar(text[i])))
            {
                return null;
            }
            return text[start..i].ToUpperInvariant();
        }

        // One part of a name: [bracketed] (]] stands for ]), "quoted" ("" stands for "), or plain. Unquoted, as SQL Server
        // reports it. null when there is none, or its quote isn't closed.
        private static string? NamePart(string text, ref int i)
        {
            if (i >= text.Length)
            {
                return null;
            }
            if (text[i] is '[' or '"')
            {
                var close = text[i] == '[' ? ']' : '"';
                var part = new StringBuilder();
                i++;
                while (i < text.Length)
                {
                    if (text[i] == close)
                    {
                        if (i + 1 < text.Length && text[i + 1] == close)
                        {
                            part.Append(close);
                            i += 2;
                            continue;
                        }
                        i++;
                        return part.ToString();
                    }
                    part.Append(text[i]);
                    i++;
                }
                return null;
            }
            var start = i;
            while (i < text.Length && IsNameChar(text[i]))
            {
                i++;
            }
            return i > start ? text[start..i] : null;
        }

        // Blanks, -- comments to the end of the line (or a lone '\r'), and /* */ comments, which nest in T-SQL.
        internal static void SkipTrivia(string text, ref int i)
        {
            while (i < text.Length)
            {
                if (SqlServerScriptSplitter.IsBlank(text[i]))
                {
                    i++;
                }
                else if (text[i] == '-' && i + 1 < text.Length && text[i + 1] == '-')
                {
                    while (i < text.Length && text[i] is not ('\n' or '\r'))
                    {
                        i++;
                    }
                }
                else if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    var depth = 0;
                    do
                    {
                        if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*')
                        {
                            depth++;
                            i += 2;
                        }
                        else if (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '/')
                        {
                            depth--;
                            i += 2;
                        }
                        else
                        {
                            i++;
                        }
                    }
                    while (depth > 0 && i < text.Length);
                }
                else
                {
                    return;
                }
            }
        }

        // The characters of a plain name, as the script splitter reads a word: letters, digits, _, @, #, $, and anything
        // from U+0080 that isn't a blank.
        private static bool IsNameChar(char c)
            => char.IsAsciiLetterOrDigit(c) || c is '_' or '@' or '#' or '$' || (c >= '\u0080' && !SqlServerScriptSplitter.IsBlank(c));
    }
}

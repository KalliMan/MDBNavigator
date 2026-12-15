using System.Text;

namespace MDBNavigator.Providers.SqlServer
{
    // Where a batch's error is in the script (spec, errors and messages). SQL Server reports a line of the batch, counted
    // from the start of the text that was sent (comments before the first word included) by '\n' alone: '\r\n' counts
    // once, and a lone '\r' doesn't start a line (all checked on SQL Server 2022). For a syntax error or an unknown column
    // the line is that of the word at fault; for an error found while the statement ran (a division by zero, a duplicate
    // key, a missing table) it is the line where the statement starts. SQL Server also reports an error inside a function
    // at the statement that called it. An error inside dynamic SQL (EXEC ('...'), sp_executesql) comes with a line of
    // that string and nothing to say so: see InsideString.
    internal static class SqlServerErrorPlace
    {
        private static readonly HashSet<string> ModuleKinds = new(StringComparer.Ordinal) { "PROC", "PROCEDURE", "FUNCTION", "TRIGGER", "VIEW" };

        // The error's place as an index into the script, or null when it has none in the user's text.
        internal static int? OffsetInScript(SqlServerBatchError error, SqlServerBatch batch)
        {
            // An error SQL Server reports inside a procedure or trigger counts its line in that module's own text. The
            // exception is the module this batch creates or alters: its text is the batch. A batch CreatedModuleName
            // recognises is one CREATE or ALTER, which T-SQL requires to stand alone, and it runs nothing, it only compiles
            // the module; so an error there that names that module (bare, as SQL Server names it: "p2" for CREATE PROCEDURE
            // dbo.p2) comes from compiling it. A called module's name is reported as the call wrote it ("p", "dbo.p"), but
            // such a batch calls nothing.
            if (error.Procedure.Length > 0
                && !string.Equals(error.Procedure, CreatedModuleName(batch.Text), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (OffsetOfLine(batch.Text, error.LineNumber) is not { } inBatch)
            {
                return null;
            }
            // A line that starts inside a string literal can't be where an error starts: it is a line of dynamic SQL
            // (EXEC ('...')) that SQL Server counted in the string, landing on the batch's line of that number. A wrong
            // mark would be worse than none (checked: "select 1\nexec ('select 1\nselect 2\nselect nosuch')" gives
            // line 3).
            return InsideString(batch.Text, inBatch) ? null : batch.Offset + inBatch;
        }

        // Whether index is inside a string literal of text: after a string's opening quote, and at or before its closing
        // quote (or the end of the text, when it isn't closed). Reads the text from its start with the script splitter's
        // rules: -- and nested /* */ comments are skipped, so a quote in them starts nothing; [names] and "names" are
        // skipped with their doubled closing character, so the quote in [it's] starts nothing; '...' (also N'...', N
        // being just the word before it) is a string, in which '' stands for a quote.
        internal static bool InsideString(string text, int index)
        {
            var i = 0;
            while (i < text.Length && i <= index)
            {
                var c = text[i];
                if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
                {
                    while (i < text.Length && text[i] != '\n')
                    {
                        i++;
                    }
                }
                else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    SkipTrivia(text, ref i);
                }
                else if (c is '\'' or '"' or '[')
                {
                    var open = i;
                    var close = c == '[' ? ']' : c;
                    i++;
                    while (i < text.Length)
                    {
                        if (text[i] == close)
                        {
                            if (i + 1 < text.Length && text[i + 1] == close)
                            {
                                i += 2;
                                continue;
                            }
                            break;
                        }
                        i++;
                    }
                    // i is the closing character, or text.Length when there is none.
                    if (c == '\'' && index > open && index <= i)
                    {
                        return true;
                    }
                    i++;
                }
                else
                {
                    i++;
                }
            }
            return false;
        }

        // The first character of 1-based line `line` of text that isn't white space; the end of the line when it has none
        // (the UI then marks the word before it). null for line 0 (SQL Server gave none: a timeout, a lost connection) and
        // for a line past the end of the text.
        internal static int? OffsetOfLine(string text, int line)
        {
            if (line < 1)
            {
                return null;
            }
            var index = 0;
            for (var current = 1; current < line; current++)
            {
                var newline = text.IndexOf('\n', index);
                if (newline < 0)
                {
                    return null;
                }
                index = newline + 1;
            }
            while (index < text.Length && text[index] != '\n' && char.IsWhiteSpace(text[index]))
            {
                index++;
            }
            return index;
        }

        // The name of the procedure, function, trigger or view a batch creates or alters (CREATE [OR ALTER] or ALTER, then
        // PROC, PROCEDURE, FUNCTION, TRIGGER or VIEW, then a name of one to three parts), as SQL Server names it in a compile
        // error: the last part, unquoted ("My Proc] x" for [dbo].[My Proc]] x]). T-SQL requires such a statement to be the
        // whole batch, so nothing else in the batch can raise an error under that name. Comments and white space may stand
        // between the words, as in the script splitter. null for any other batch, and for a name that is cut off.
        internal static string? CreatedModuleName(string text)
        {
            var i = 0;
            var word = NextWord(text, ref i);
            if (word == "CREATE")
            {
                word = NextWord(text, ref i);
                if (word == "OR")
                {
                    if (NextWord(text, ref i) != "ALTER")
                    {
                        return null;
                    }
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

            while (true)
            {
                SkipTrivia(text, ref i);
                var part = NamePart(text, ref i);
                if (part is null)
                {
                    return null;
                }
                SkipTrivia(text, ref i);
                if (i < text.Length && text[i] == '.')
                {
                    i++;
                    continue;
                }
                return part;
            }
        }

        // The next keyword, upper case, after comments and white space; null when what comes next isn't a plain word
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

        // White space, -- comments to the end of the line, and /* */ comments, which nest in T-SQL.
        private static void SkipTrivia(string text, ref int i)
        {
            while (i < text.Length)
            {
                if (char.IsWhiteSpace(text[i]))
                {
                    i++;
                }
                else if (text[i] == '-' && i + 1 < text.Length && text[i + 1] == '-')
                {
                    while (i < text.Length && text[i] != '\n')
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
        // from U+0080 that isn't white space.
        private static bool IsNameChar(char c)
            => char.IsAsciiLetterOrDigit(c) || c is '_' or '@' or '#' or '$' || (c >= '\u0080' && !char.IsWhiteSpace(c));
    }
}

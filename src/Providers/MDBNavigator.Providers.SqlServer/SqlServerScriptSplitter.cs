using MDBNavigator.Providers.Abstractions;
using System.Text;

namespace MDBNavigator.Providers.SqlServer
{
    // One batch of a script: the text between two GO lines, sent to the server as one command.
    // Text: as written, from its first character that isn't white space (comments count) to the end of the line before
    //   the next GO line, trimmed at the end. Comments stay in.
    // Line: 1-based line, in the script, of its first character that is neither white space nor comment.
    // Offset: 0-based index in the script of Text's first character, so script.Substring(Offset, Text.Length) == Text.
    // LeadingWord: its first keyword, upper-cased, when that is the first thing in it (semicolons before it are skipped,
    //   so ";WITH" counts as WITH); null when it starts with anything else.
    // TopLevelSelects: SELECT keywords outside parentheses, without those that a UNION, EXCEPT or INTERSECT joins on.
    // HasNonReadingWord: one of SqlServerScriptSplitter.NonReadingWords appears in it as a keyword, or FETCH other than
    //   right after ROW or ROWS.
    // NotForAnalyzeWord: the first of SqlServerScriptSplitter.NotForAnalyzeWords in it, or null.
    public sealed record SqlServerBatch(string Text, int Line, int Offset, string? LeadingWord, int TopLevelSelects, bool HasNonReadingWord,
        string? NotForAnalyzeWord = null);

    // Splits a script into its batches at the GO lines, as SSMS and sqlcmd do (spec decision 3). A batch is what the app
    // calls a statement everywhere else: one StatementStarted, one StatementFinished, one line in the Messages tab.
    // A GO line holds only GO (any case), with blanks around it and maybe a -- comment after it. A GO inside a /* */
    // comment (they nest), a '...' or N'...' string, a [...] name or a "..." name doesn't split. GO with a count (GO 5)
    // is refused before anything runs: a batch that runs several times can't be one line in the Messages tab.
    // The scan also notes the words SqlServerStatementRules needs, as PostgresScriptSplitter does.
    public static class SqlServerScriptSplitter
    {
        // Words that begin or belong to a statement that changes something (data, schema, permissions, a transaction,
        // the session's settings, the database in use), reports something (PRINT, RAISERROR, THROW) or returns its own
        // result (READTEXT). A batch with one of them is never cancelled at the row limit: a cancel ends the whole batch,
        // so the statement would not run (SqlServerStatementRules). The spec's nine words (INSERT, UPDATE, DELETE, MERGE,
        // INTO, EXEC, EXECUTE, BEGIN, COMMIT) and the rest of T-SQL's statements that aren't SELECT.
        // END is left out: CASE ... END belongs in a SELECT, and a block's END needs BEGIN first. FETCH counts too, but
        // not right after ROW or ROWS (OFFSET 10 ROWS FETCH NEXT ...), where it belongs in a SELECT; a cursor's FETCH
        // needs no CURSOR in the same batch, because cursors are global by default; for the same reason OPEN, CLOSE and
        // DEALLOCATE count (a cursor declared in an earlier batch is opened here). ADD (ADD SIGNATURE, ADD SENSITIVITY
        // CLASSIFICATION), OPEN and CLOSE (SYMMETRIC KEY) and CONVERSATION (END, MOVE, GET CONVERSATION) belong to
        // statements that change something too. A column named like one of these words only costs time (the rows are read away).
        public static readonly IReadOnlySet<string> NonReadingWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "ADD", "ALTER", "BACKUP", "BEGIN", "BULK", "CHECKPOINT", "CLOSE", "COMMIT", "CONVERSATION", "CREATE", "CURSOR", "DBCC",
            "DEALLOCATE", "DELETE", "DENY", "DISABLE", "DROP", "ENABLE", "EXEC", "EXECUTE", "GRANT", "INSERT", "INTO", "KILL",
            "MERGE", "OPEN", "PRINT", "RAISERROR", "READTEXT", "RECEIVE", "RECONFIGURE", "RESTORE", "REVERT", "REVOKE", "ROLLBACK",
            "SAVE", "SEND", "SET", "SETUSER", "SHUTDOWN", "THROW", "TRUNCATE", "UPDATE", "UPDATETEXT", "USE", "WRITETEXT",
        };

        // Words that keep a batch from Explain Analyze, which runs it and rolls it back (SqlServerShowplan): they end the
        // transaction (COMMIT, ROLLBACK), may hide a statement that does (EXEC) or runs on another server (OPENQUERY), stop the guard against that
        // (SqlServerQueryRunner.BeginAnalyze), or begin a statement that isn't a query and that a rollback may not undo. All but
        // the two SET options are reserved, so a column can't be named like one without brackets.
        internal static readonly IReadOnlySet<string> NotForAnalyzeWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "ALTER", "ANSI_DEFAULTS", "BACKUP", "CHECKPOINT", "COMMIT", "CREATE", "DBCC", "DENY", "DROP", "EXEC", "EXECUTE", "GRANT",
            "IMPLICIT_TRANSACTIONS", "KILL", "OPENDATASOURCE", "OPENQUERY", "OPENROWSET", "RECONFIGURE", "RESTORE", "REVOKE", "ROLLBACK", "SHUTDOWN", "TRUNCATE", "UPDATETEXT", "WRITETEXT",
        };

        public static IReadOnlyList<SqlServerBatch> Split(string script) => Scan(script, null);

        // The same text as one batch for Split, whatever it holds. To SQL Server, GO is a name like any other, so a stored
        // procedure may have a line with only GO (a table alias, say); a script with that line would end there, and what
        // follows would run on its own. Every GO that Split would see as a GO line becomes [GO], which is the same name to
        // SQL Server (with a count or a comment after it too). Except after GOTO: a label can't be bracketed, so a comment
        // before it hides it from the GO rule.
        // A lone '\r' ends a line here, because the editor turns it into a line break before the script is run.
        internal static string BracketGoLines(string text)
        {
            var goWords = new List<(int Start, bool AfterGoto)>();
            Scan(text, goWords);
            if (goWords.Count == 0)
            {
                return text;
            }
            var result = new StringBuilder(text.Length + (goWords.Count * 4));
            var copied = 0;
            foreach (var (start, afterGoto) in goWords)
            {
                var word = text.Substring(start, 2);
                result.Append(text, copied, start - copied).Append(afterGoto ? $"/**/{word}" : $"[{word}]");
                copied = start + 2;
            }
            return result.Append(text, copied, text.Length - copied).ToString();
        }

        // Reads a script once. With goWords, a GO line splits nothing: the place of its GO is added there.
        private static List<SqlServerBatch> Scan(string script, List<(int Start, bool AfterGoto)>? goWords)
        {
            var batches = new List<SqlServerBatch>();
            var length = script.Length;
            var line = 1;
            var i = 0;
            var atLineStart = true;

            // State of the batch being read.
            var textStart = -1;            // first non-white-space character after the previous GO line (comments count)
            var firstLine = 0;             // line of the first significant character; 0 = none yet
            var leadingDone = false;       // the first significant token (other than ;) has been seen
            string? leadingWord = null;
            var parenDepth = 0;
            var numberEnd = -1;            // where the last number ended
            string? previousTopLevelWord = null;
            string? previousWord = null;   // the previous keyword at any depth, for FETCH
            var topLevelSelects = 0;
            var hasNonReadingWord = false;
            string? notForAnalyzeWord = null;

            void MarkSignificant()
            {
                if (firstLine == 0)
                {
                    firstLine = line;
                }
            }

            void StartText()
            {
                if (textStart < 0)
                {
                    textStart = i;
                }
            }

            void EndBatch(int end)
            {
                if (firstLine != 0)
                {
                    var text = script.Substring(textStart, end - textStart).TrimEnd();
                    batches.Add(new SqlServerBatch(text, firstLine, textStart, leadingWord, topLevelSelects, hasNonReadingWord, notForAnalyzeWord));
                }
                textStart = -1;
                firstLine = 0;
                leadingDone = false;
                leadingWord = null;
                parenDepth = 0;
                previousTopLevelWord = null;
                previousWord = null;
                topLevelSelects = 0;
                hasNonReadingWord = false;
                notForAnalyzeWord = null;
            }

            while (i < length)
            {
                // Rule 1: a GO line. Only at the start of a line outside comments, strings and names: those are read
                // whole below, so the loop never stops inside one.
                if (atLineStart)
                {
                    atLineStart = false;
                    var goLine = ReadGoLine(script, i, endsAtCarriageReturn: goWords is not null);
                    if (goLine is { } found && goWords is not null)
                    {
                        goWords.Add((found.Start, previousWord == "GOTO"));
                    }
                    else if (goLine is { } go)
                    {
                        if (go.HasCount)
                        {
                            throw new InvalidScriptException(
                                $"GO with a count isn't supported (line {line}): each batch runs once. Repeat the batch, or loop with WHILE.");
                        }
                        EndBatch(i);
                        i = go.End;
                        continue;
                    }
                }

                var c = script[i];

                if (c == '\n')
                {
                    line++;
                    i++;
                    atLineStart = true;
                    continue;
                }
                if (IsBlank(c))
                {
                    atLineStart = c == '\r' && goWords is not null;
                    i++;
                    continue;
                }

                // Rule 2: a line comment. SQL Server ends it at a lone '\r' too, and at no other control character or
                // Unicode space (checked on 2022), though it counts lines by '\n' only.
                if (c == '-' && Peek(script, i + 1) == '-')
                {
                    StartText();
                    while (i < length && script[i] is not ('\n' or '\r'))
                    {
                        i++;
                    }
                    continue;
                }

                // Rule 3: a block comment; they nest in T-SQL.
                if (c == '/' && Peek(script, i + 1) == '*')
                {
                    StartText();
                    var depth = 1;
                    i += 2;
                    while (i < length && depth > 0)
                    {
                        if (script[i] == '/' && Peek(script, i + 1) == '*')
                        {
                            depth++;
                            i += 2;
                        }
                        else if (script[i] == '*' && Peek(script, i + 1) == '/')
                        {
                            depth--;
                            i += 2;
                        }
                        else
                        {
                            if (script[i] == '\n')
                            {
                                line++;
                            }
                            i++;
                        }
                    }
                    continue;
                }

                StartText();
                MarkSignificant();

                // Rule 4: a string ('...', and N'...' after the word N), a quoted name ("...") or a bracketed name ([...]).
                // A doubled closing character stands for itself.
                if (c is '\'' or '"' or '[')
                {
                    leadingDone = true;
                    var close = c == '[' ? ']' : c;
                    i++;
                    while (i < length)
                    {
                        if (script[i] == close)
                        {
                            if (Peek(script, i + 1) == close)
                            {
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        if (script[i] == '\n')
                        {
                            line++;
                        }
                        i++;
                    }
                    continue;
                }

                // Rule 5: a number or an amount of money. It ends where SQL Server ends it, because a keyword may follow
                // without a blank: "select 1commit" commits.
                if (IsAsciiDigit(c) || IsMoneySign(c))
                {
                    leadingDone = true;
                    i = SkipNumber(script, i);
                    numberEnd = i;
                    continue;
                }

                // Rule 6: a word: a keyword, a name, a @variable or a #temporary table. A word right after a dot is the
                // later part of a name (dbo.[update] written dbo.update), not a keyword, unless the dot ends a number (1.).
                if (IsWordStart(c))
                {
                    var start = i;
                    i++;
                    while (i < length && (IsWordStart(script[i]) || IsAsciiDigit(script[i]) || script[i] == '$'))
                    {
                        i++;
                    }
                    var word = script.Substring(start, i - start).ToUpperInvariant();
                    var isNamePart = start > 0 && script[start - 1] == '.' && start != numberEnd;

                    if (!leadingDone)
                    {
                        leadingDone = true;
                        leadingWord = word;
                    }
                    if (!isNamePart)
                    {
                        if (NonReadingWords.Contains(word) || (word == "FETCH" && previousWord is not ("ROW" or "ROWS")))
                        {
                            hasNonReadingWord = true;
                        }
                        if (notForAnalyzeWord is null && NotForAnalyzeWords.Contains(word))
                        {
                            notForAnalyzeWord = word;
                        }
                        if (parenDepth == 0)
                        {
                            if (word == "SELECT" && previousTopLevelWord is not ("UNION" or "ALL" or "EXCEPT" or "INTERSECT"))
                            {
                                topLevelSelects++;
                            }
                            previousTopLevelWord = word;
                        }
                        previousWord = word;
                    }
                    continue;
                }

                // Rule 7: parentheses, so a SELECT inside them (a subquery, a CTE's body) isn't a statement of its own.
                if (c == '(')
                {
                    leadingDone = true;
                    parenDepth++;
                    i++;
                    continue;
                }
                if (c == ')')
                {
                    leadingDone = true;
                    if (parenDepth > 0)
                    {
                        parenDepth--;
                    }
                    i++;
                    continue;
                }

                // Rule 8: any other character. A semicolon before the first word doesn't count (";WITH").
                if (c != ';')
                {
                    leadingDone = true;
                }
                i++;
            }

            // The script's end ends the last batch.
            if (textStart >= 0)
            {
                EndBatch(length);
            }

            return batches;
        }

        // A GO line starting at index (the start of a line): blanks, GO in any case, blanks, maybe a count, blanks, maybe
        // a -- comment, then the end of the line. Start: the index of its GO. End: the index of the line's '\n' (or the
        // script's end), which the caller reads next. Null when the line is anything else.
        // endsAtCarriageReturn: a lone '\r' ends the line too (BracketGoLines).
        private static (int Start, int End, bool HasCount)? ReadGoLine(string s, int index, bool endsAtCarriageReturn)
        {
            var j = SkipBlanks(s, index, endsAtCarriageReturn);
            if (j + 2 > s.Length || (s[j] is not ('G' or 'g')) || (s[j + 1] is not ('O' or 'o')))
            {
                return null;
            }
            var start = j;
            j += 2;
            // "GO" must be a word of its own: GOTO and GO1 are not GO lines.
            var afterGo = j;
            j = SkipBlanks(s, j, endsAtCarriageReturn);
            var hasCount = false;
            if (j < s.Length && IsAsciiDigit(s[j]))
            {
                if (j == afterGo)
                {
                    return null;
                }
                while (j < s.Length && IsAsciiDigit(s[j]))
                {
                    j++;
                }
                hasCount = true;
                j = SkipBlanks(s, j, endsAtCarriageReturn);
            }
            if (j + 1 < s.Length && s[j] == '-' && s[j + 1] == '-')
            {
                while (j < s.Length && s[j] is not ('\n' or '\r'))
                {
                    j++;
                }
                // The '\r' of a Windows line end. After a lone one the line goes on: with code there, it is no GO line.
                j = SkipBlanks(s, j, endsAtCarriageReturn);
            }
            return j == s.Length || s[j] == '\n' || (endsAtCarriageReturn && s[j] == '\r') ? (start, j, hasCount) : null;
        }

        // Blanks on one line: white space other than the line break ('\r' of a Windows line end included, unless it ends
        // the line itself).
        private static int SkipBlanks(string s, int index, bool endsAtCarriageReturn)
        {
            while (index < s.Length && s[index] != '\n' && !(endsAtCarriageReturn && s[index] == '\r') && char.IsWhiteSpace(s[index]))
            {
                index++;
            }
            return index;
        }

        // What SQL Server reads as a blank between two words (checked on 2022): the control characters, Unicode's spaces,
        // and the zero-width space (U+200B), which .NET doesn't count as white space.
        internal static bool IsBlank(char c) => c is (> '\0' and <= ' ') or (char)0x200B || char.IsWhiteSpace(c);

        private static char Peek(string s, int index) => index < s.Length ? s[index] : '\0';

        private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

        // The index after the number that starts at index, read as SQL Server reads it (checked on 2022): 0x and hexadecimal
        // digits; a money sign with or without a number; or digits, a fraction and an exponent, each as short as "1." or
        // "1e". So "1ecommit" is 1e and COMMIT, and "0x1commit" is 0x1c and a name.
        private static int SkipNumber(string s, int index)
        {
            var i = index;
            if (s[i] == '0' && Peek(s, i + 1) is 'x' or 'X')
            {
                i += 2;
                while (char.IsAsciiHexDigit(Peek(s, i)))
                {
                    i++;
                }
                return i;
            }
            var isMoney = IsMoneySign(s[i]);
            if (isMoney)
            {
                i++;
                // One sign after it belongs to the amount: "$-.commit" is an amount and COMMIT (checked on 2022).
                if (Peek(s, i) is '+' or '-')
                {
                    i++;
                }
            }
            while (IsAsciiDigit(Peek(s, i)))
            {
                i++;
            }
            if (Peek(s, i) == '.')
            {
                i++;
                while (IsAsciiDigit(Peek(s, i)))
                {
                    i++;
                }
            }
            if (!isMoney && Peek(s, i) is 'e' or 'E')
            {
                i++;
                if (Peek(s, i) is '+' or '-')
                {
                    i++;
                }
                while (IsAsciiDigit(Peek(s, i)))
                {
                    i++;
                }
            }
            return i;
        }

        // The signs SQL Server takes as the start of an amount of money (checked on 2022, every character of Unicode's
        // basic plane). Inside a word they are part of it.
        private static bool IsMoneySign(char c) => c is '$' or (>= '\u00A2' and <= '\u00A5') or '\u09F2' or '\u09F3' or '\u0E3F' or '\u17DB'
            or (>= '\u20A0' and <= '\u20B1') or '\uFDFC' or '\uFE69' or '\uFF04' or '\uFFE0' or '\uFFE1' or '\uFFE5' or '\uFFE6';

        private static bool IsAsciiLetter(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

        // A letter, an underscore, @ (variables), # (temporary tables) or any character from U+0080 up that is not a blank:
        // SQL Server reads a no-break space (U+00A0) or an ideographic space (U+3000) between two words as a blank, so
        // "create<NBSP>table" is two keywords, not one name.
        private static bool IsWordStart(char c) => IsAsciiLetter(c) || c is '_' or '@' or '#' || (c >= '\u0080' && !IsBlank(c));
    }
}

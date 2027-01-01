using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.Oracle
{
    // Splits a script into its statements, as SQL*Plus and SQL Developer do (spec, "Running scripts"): SQL ends at a semicolon, which
    // isn't sent, because servers before 23 refuse it; PL/SQL has semicolons of its own and ends at a line with only a slash.
    // A few of SQL*Plus' own lines are understood, and the others refused before anything runs: the server knows none of them.
    internal static class OracleScriptSplitter
    {
        internal const string Prompt = "PROMPT";
        internal const string Note = "NOTE";
        private const string ExecPrefix = "BEGIN ";
        // On a line of its own, so that a comment at the end of the EXEC line can't swallow it.
        internal const string ExecSuffix = "\nEND;";

        // SQL*Plus' commands that the app doesn't have, with the shortest form SQL*Plus takes. No SQL statement begins with one of them.
        private static readonly (string Word, int Shortest)[] Refused =
        [
            ("ACCEPT", 3), ("APPEND", 1), ("ARCHIVE", 7), ("ATTRIBUTE", 4), ("BREAK", 3), ("BTITLE", 3), ("CHANGE", 1), ("CLEAR", 2), ("COLUMN", 3),
            ("COMPUTE", 4), ("CONNECT", 4), ("COPY", 4), ("DEFINE", 3), ("DEL", 3), ("DESCRIBE", 4), ("DISCONNECT", 4), ("EDIT", 2), ("EXIT", 4),
            ("GET", 3), ("HELP", 4), ("HOST", 2), ("INPUT", 1), ("LIST", 1), ("PASSWORD", 5), ("PAUSE", 3), ("PRINT", 3), ("QUIT", 4),
            ("RECOVER", 7), ("REPFOOTER", 4), ("REPHEADER", 4), ("RUN", 1), ("SAVE", 3), ("SHOW", 3), ("SHUTDOWN", 8), ("SPOOL", 3), ("START", 3),
            ("STARTUP", 7), ("STORE", 5), ("TIMING", 4), ("TTITLE", 3), ("UNDEFINE", 5), ("VARIABLE", 3), ("WHENEVER", 8), ("XQUERY", 6)
        ];

        // After CREATE and the words that may follow it: what these make is PL/SQL (or Java, or JavaScript), with semicolons inside.
        private static readonly HashSet<string> Units = ["PROCEDURE", "FUNCTION", "PACKAGE", "TRIGGER", "TYPE", "JAVA", "MODULE"];
        private static readonly HashSet<string> BeforeUnit = ["OR", "REPLACE", "EDITIONABLE", "NONEDITIONABLE", "AND", "RESOLVE", "COMPILE", "NOFORCE", "MLE"];

        public static OracleScript Split(string script) => new Scanner(script).Run();

        private static bool IsBlank(char c) => c is ' ' or (>= '\t' and <= '\r');

        private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#';

        private sealed class Scanner
        {
            private readonly string _script;
            private readonly List<OracleStatement> _statements = [];
            private readonly List<OracleScriptNote> _notes = [];
            private readonly List<int> _idleSlashes = [];
            private readonly List<int> _skipped = [];
            private int _i;
            private int _line = 1;

            // State of the statement being read.
            private int _textStart = -1;     // its first character that isn't white space (comments count)
            private int _firstLine;          // line of the first character that is no comment either; 0 = none yet
            private readonly List<string> _words = [];    // its first words, upper case, up to where Decide knows enough
            private bool _wordsOver;         // something else than a word came: what follows says nothing about the kind
            private bool _isPlSql;
            private bool _isWithFunction;
            private bool _isOtherLanguage;  // Java or JavaScript, whose quotes and comments aren't SQL's
            private int _semicolon = -1;    // the last one inside PL/SQL that only blanks and comments follow so far
            private string _before = "";     // the word right before this place, "" after anything else
            private string _beforeThat = "";

            public Scanner(string script) => _script = script;

            public OracleScript Run()
            {
                while (_i < _script.Length)
                {
                    Next();
                }
                EndStatement(_script.Length);
                AddScriptNotes();
                return new OracleScript(_statements, _notes);
            }

            // At each position the first rule that fits wins.
            private void Next()
            {
                var c = _script[_i];

                // Rule 1: white space. \n counts the line, so CRLF works.
                if (IsBlank(c))
                {
                    Advance(1);
                    return;
                }

                // Rule 2: a line with only a slash ends the statement, of either kind.
                if (c == '/' && IsAloneOnLine())
                {
                    if (_firstLine == 0)
                    {
                        // After a statement that has ended already. SQL*Plus would run it a second time.
                        _idleSlashes.Add(_line);
                        _textStart = -1;
                    }
                    else
                    {
                        EndStatement(_i);
                    }
                    _i++;
                    return;
                }

                // In Java and JavaScript an apostrophe in a comment opens no string: only the slash above ends them.
                if (_isOtherLanguage)
                {
                    _i++;
                    return;
                }

                // Rule 3: SQL*Plus' own lines, only where a statement would begin.
                if (_firstLine == 0 && ReadClientLine())
                {
                    return;
                }

                if (_textStart < 0)
                {
                    _textStart = _i;
                }

                // Rule 4: comments. They don't nest, and hints are comments that are sent like the others.
                if (At("--"))
                {
                    _i = LineEnd(_i);
                    return;
                }
                if (At("/*"))
                {
                    SkipTo("*/", _i + 2);
                    return;
                }

                // Rule 5: the semicolon ends SQL. In PL/SQL it is text.
                if (c == ';' && !_isPlSql)
                {
                    if (_firstLine == 0)
                    {
                        // Nothing before it, as in ";;".
                        _textStart = -1;
                    }
                    else
                    {
                        EndStatement(_i);
                    }
                    _i++;
                    return;
                }

                if (_firstLine == 0)
                {
                    _firstLine = _line;
                }

                _semicolon = c == ';' ? _i : -1;

                // Rule 6: quoted text. A doubled quote is two texts next to each other, which comes to the same.
                if (c is '\'' or '"')
                {
                    if (c == '"' && !_wordsOver && _words is ["WITH", "FUNCTION" or "PROCEDURE"])
                    {
                        BeginWithFunction(true);
                    }
                    _wordsOver = true;
                    _before = "";
                    SkipTo(c.ToString(), _i + 1);
                    return;
                }

                // Rule 7: a word, and with it q'[...]', whose q is the last letter before the quote.
                if (IsWordPart(c))
                {
                    ReadWord();
                    return;
                }

                // Rule 8: a label begins a block.
                if (At("<<") && _words.Count == 0 && !_wordsOver)
                {
                    _isPlSql = true;
                    _words.Add("BEGIN");
                }

                // Rule 9: anything else is part of the statement. A bracket before the first word is a query's: (SELECT ...).
                if (c != '(' || _words.Count > 0)
                {
                    _wordsOver = true;
                }
                _before = "";
                _i++;
            }

            private void ReadWord()
            {
                var start = _i;
                while (_i < _script.Length && IsWordPart(_script[_i]))
                {
                    _i++;
                }
                var word = _script[start.._i];
                if (_i < _script.Length && _script[_i] == '\'' && word.ToUpperInvariant() is "Q" or "NQ")
                {
                    _wordsOver = true;
                    ReadAlternativeQuote();
                    return;
                }
                word = word.ToUpperInvariant();
                if (!_wordsOver)
                {
                    _words.Add(word);
                    Decide();
                }
                // Also further in: CREATE VIEW v AS WITH FUNCTION f ..., INSERT INTO t WITH FUNCTION f .... START WITH is something else.
                else if (!_isPlSql && word is ("FUNCTION" or "PROCEDURE") && _before == "WITH" && _beforeThat != "START" && IsNameNext())
                {
                    BeginWithFunction(true);
                }
                (_beforeThat, _before) = (_before, word);
            }

            private bool IsNameNext()
            {
                var next = _i;
                while (next < _script.Length && IsBlank(_script[next]))
                {
                    next++;
                }
                return next < _script.Length && (_script[next] == '"' || (char.IsLetter(_script[next]) && NextWord(next) != "AS"));
            }

            // q'[...]': the character after the quote and its partner; blanks can't be one.
            private void ReadAlternativeQuote()
            {
                if (_i + 1 >= _script.Length || IsBlank(_script[_i + 1]))
                {
                    SkipTo("'", _i + 1);
                    return;
                }
                var open = _script[_i + 1];
                var close = open switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', _ => open };
                SkipTo($"{close}'", _i + 2);
            }

            // After each of the first words: whether the statement is PL/SQL.
            private void Decide()
            {
                var last = _words[^1];
                switch (_words[0])
                {
                    case "BEGIN" or "DECLARE":
                        _isPlSql = true;
                        _wordsOver = true;
                        break;
                    case "WITH":
                        // A query with a function of its own: WITH FUNCTION name. (WITH function AS (SELECT ...) is a query with that name.)
                        if (_words.Count > 2)
                        {
                            BeginWithFunction(last != "AS");
                        }
                        else if (_words.Count == 2 && last is not ("FUNCTION" or "PROCEDURE"))
                        {
                            _wordsOver = true;
                        }
                        break;
                    case "CREATE":
                        if (_words.Count > 1 && !BeforeUnit.Contains(last))
                        {
                            _isPlSql = Units.Contains(last);
                            _isOtherLanguage = last is "JAVA" or "MODULE";
                            _wordsOver = true;
                        }
                        break;
                    default:
                        _wordsOver = _words.Count > 1;
                        break;
                }
            }

            private void BeginWithFunction(bool isFunction)
            {
                _isPlSql = _isWithFunction = isFunction;
                _wordsOver = true;
            }

            private void EndStatement(int end)
            {
                // Only blanks and comments: dropped.
                if (_firstLine != 0)
                {
                    // A query with a function of its own is a query all the same, whose last semicolon servers before 23 refuse, also
                    // with a comment after it.
                    var text = _script[_textStart..(_isWithFunction && _semicolon >= 0 ? _semicolon : end)].TrimEnd();
                    if (_isWithFunction)
                    {
                        text = text.TrimEnd(';').TrimEnd();
                    }
                    _statements.Add(new OracleStatement(text, _firstLine, _textStart, Kind(), IsCommit: _words is ["COMMIT", ..]));
                }
                _textStart = -1;
                _firstLine = 0;
                _words.Clear();
                _wordsOver = false;
                _isPlSql = false;
                _isWithFunction = false;
                _isOtherLanguage = false;
                _semicolon = -1;
                _before = _beforeThat = "";
            }

            private OracleStatementKind Kind() => _words.FirstOrDefault() switch
            {
                "SELECT" or "WITH" or "LOCK" => OracleStatementKind.Query,
                "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "EXPLAIN" => OracleStatementKind.Change,
                "COMMIT" or "ROLLBACK" or "SAVEPOINT" => OracleStatementKind.Transaction,
                "SET" when _words is [_, "TRANSACTION", ..] => OracleStatementKind.Transaction,
                "BEGIN" or "DECLARE" or "CALL" => OracleStatementKind.Block,
                _ => OracleStatementKind.Other
            };

            // One of SQL*Plus' own lines, read whole. False: it is no such line.
            private bool ReadClientLine()
            {
                var c = _script[_i];
                if (c is '@' or '!')
                {
                    throw NotSupported(c.ToString());
                }
                if (!char.IsAsciiLetter(c))
                {
                    return false;
                }

                var wordEnd = _i;
                while (wordEnd < _script.Length && IsWordPart(_script[wordEnd]))
                {
                    wordEnd++;
                }
                var word = _script[_i..wordEnd].ToUpperInvariant();
                switch (word)
                {
                    // These two end with their line, also after a hyphen, which carries SQL*Plus' other lines on: a line of hyphens is
                    // common here, and the statement after it must not get lost.
                    case "REM" or "REMARK":
                        SkipClientLine(LineEnd(_i));
                        return true;
                    case "PRO" or "PROMPT":
                        _notes.Add(new OracleScriptNote(_statements.Count, Prompt, _script[wordEnd..LineEnd(wordEnd)].Trim()));
                        SkipClientLine(LineEnd(_i));
                        return true;
                    case "EXEC" or "EXECUTE":
                        ReadExec(wordEnd);
                        return true;
                    case "SET" when WordBeyond(wordEnd) is not ("TRANSACTION" or "ROLE" or "CONSTRAINT" or "CONSTRAINTS"):
                    case "SHO" or "SHOW" when NextWord(wordEnd) is var what && what.Length >= 3 && "ERRORS".StartsWith(what, StringComparison.Ordinal):
                        _skipped.Add(_line);
                        SkipClientLine(ClientLineEnd());
                        return true;
                    default:
                        // The whole word must be one or its beginning: DELETE isn't DEL, and SAVEPOINT isn't SAVE.
                        if (Refused.Any(command => word.Length >= command.Shortest && command.Word.StartsWith(word, StringComparison.Ordinal)))
                        {
                            throw NotSupported(word);
                        }
                        return false;
                }
            }

            private InvalidScriptException NotSupported(string command)
                => new($"Line {_line}: {command} is a command of SQL*Plus, not of the server, and this app doesn't have it. Nothing was run.");

            // EXEC reads to the end of its line, or of the last one that a hyphen at the end carries on.
            private void ReadExec(int wordEnd)
            {
                var start = wordEnd;
                while (start < _script.Length && _script[start] is ' ' or '\t')
                {
                    start++;
                }
                var line = _line;
                var end = ClientLineEnd();
                var body = start < end ? _script[start..end].TrimEnd() : "";
                if (body.TrimEnd(';').Length == 0)
                {
                    throw new InvalidScriptException($"Line {line}: EXEC without a statement.");
                }
                // A hyphen that carries the line on isn't part of the statement: a blank in its place keeps every position.
                body = Unhyphened(body);
                _statements.Add(new OracleStatement($"{ExecPrefix}{body}{(body.EndsWith(';') ? "" : ";")}{ExecSuffix}", line, start,
                    OracleStatementKind.Block, PrefixLength: ExecPrefix.Length, SuffixLength: ExecSuffix.Length));
                Advance(end - _i);
                _textStart = -1;
            }

            private static string Unhyphened(string body)
            {
                var lines = body.Split('\n');
                for (var i = 0; i < lines.Length - 1; i++)
                {
                    var hyphen = lines[i].TrimEnd().Length - 1;
                    // A line of blanks after the hyphen has none.
                    if (hyphen < 0 || lines[i][hyphen] != '-')
                    {
                        continue;
                    }
                    lines[i] = $"{lines[i][..hyphen]} {lines[i][(hyphen + 1)..]}";
                }
                return string.Join('\n', lines);
            }

            private void SkipClientLine(int end)
            {
                Advance(end - _i);
                // The comments before it are dropped with it.
                _textStart = -1;
            }

            private int ClientLineEnd()
            {
                var start = _i;
                var end = LineEnd(_i);
                var last = '\0';
                while (true)
                {
                    // Only the new line is looked at: a script can have very many of them.
                    for (var at = end - 1; at >= start; at--)
                    {
                        if (!char.IsWhiteSpace(_script[at]))
                        {
                            last = _script[at];
                            break;
                        }
                    }
                    if (end >= _script.Length || last != '-')
                    {
                        return end;
                    }
                    start = end;
                    end = LineEnd(end + 1);
                }
            }

            // The next word, also past line breaks and comments.
            private string WordBeyond(int from)
            {
                while (from < _script.Length)
                {
                    if (IsBlank(_script[from]))
                    {
                        from++;
                    }
                    else if (string.CompareOrdinal(_script, from, "--", 0, 2) == 0)
                    {
                        from = LineEnd(from);
                    }
                    else if (string.CompareOrdinal(_script, from, "/*", 0, 2) == 0)
                    {
                        var close = _script.IndexOf("*/", from + 2, StringComparison.Ordinal);
                        from = close < 0 ? _script.Length : close + 2;
                    }
                    else
                    {
                        break;
                    }
                }
                return NextWord(from);
            }

            private string NextWord(int from)
            {
                while (from < _script.Length && _script[from] is ' ' or '\t')
                {
                    from++;
                }
                var end = from;
                while (end < _script.Length && IsWordPart(_script[end]))
                {
                    end++;
                }
                return _script[from..end].ToUpperInvariant();
            }

            private bool At(string text) => string.CompareOrdinal(_script, _i, text, 0, text.Length) == 0;

            private int LineEnd(int from) => from >= _script.Length ? _script.Length
                : _script.IndexOf('\n', from) is >= 0 and var end ? end : _script.Length;

            private bool IsAloneOnLine()
            {
                for (var before = _i - 1; before >= 0 && _script[before] != '\n'; before--)
                {
                    if (!IsBlank(_script[before]))
                    {
                        return false;
                    }
                }
                for (var after = _i + 1; after < _script.Length && _script[after] != '\n'; after++)
                {
                    if (!IsBlank(_script[after]))
                    {
                        return false;
                    }
                }
                return true;
            }

            // Past the next one of text, or to the end of the script when there is none.
            private void SkipTo(string text, int from)
            {
                var close = from >= _script.Length ? -1 : _script.IndexOf(text, from, StringComparison.Ordinal);
                Advance((close < 0 ? _script.Length : close + text.Length) - _i);
            }

            // Moves forward over characters that can hold a line break.
            private void Advance(int count)
            {
                for (var end = Math.Min(_i + count, _script.Length); _i < end; _i++)
                {
                    if (_script[_i] == '\n')
                    {
                        _line++;
                    }
                }
            }

            // One message for all of them, at the start: a script made by a tool can have such a line after every statement.
            private void AddScriptNotes()
            {
                if (_idleSlashes.Count > 0)
                {
                    _notes.Insert(0, new OracleScriptNote(0, Note, $"The / in {Lines(_idleSlashes)} did nothing: the statement before it had already ended at its semicolon. SQL*Plus would run that statement a second time."));
                }
                if (_skipped.Count > 0)
                {
                    _notes.Insert(0, new OracleScriptNote(0, Note, $"Skipped {Lines(_skipped)}: SET and SHOW ERRORS are commands of SQL*Plus and mean nothing here."));
                }
            }

            private static string Lines(List<int> lines) => lines.Count switch
            {
                1 => $"line {lines[0]}",
                <= 5 => $"lines {string.Join(", ", lines.SkipLast(1))} and {lines[^1]}",
                _ => $"lines {string.Join(", ", lines.Take(5))} and {lines.Count - 5} more"
            };
        }
    }
}

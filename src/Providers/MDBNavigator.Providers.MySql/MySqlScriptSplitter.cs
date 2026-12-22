using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.MySql
{
    // One statement of a script.
    // Text: as written, from its first comment or character to its end, trimmed at the end. script.Substring(Offset, Text.Length) == Text.
    // Line: 1-based line, in the script, of its first character that is neither white space nor comment.
    // Offset: 0-based index in the script of Text's first character.
    // Start: where in Text that first character is (an executable comment isn't a comment here).
    // LeadingWords: its first four bare words, upper-cased.
    // The rest is for the row limit (MySqlStatementRules):
    // Names: every bare word and every quoted name, ignoring case.
    // HasAssignment: := outside strings and comments.
    // HasSemicolon: the same for ;, so under another DELIMITER it may be several statements.
    // HasExecutableComment: /*! or, on MariaDB, /*M!.
    // HasUnknownCall: a name before a bracket that MySqlBuiltIns doesn't know, so it may be a function that writes.
    // For the hint about DELIMITER (MySqlErrorDescriber):
    // EndedBySemicolon: a ; ended it, not the script's end nor another DELIMITER.
    // And for the warnings (MySqlStatementRules.MayAskForWarnings):
    // LastUnknownCall: where in Text the last bracket of HasUnknownCall is; -1 without one.
    // And for Edit Data's filter (MySqlFilter):
    // BracketsMatch: every ( outside strings and comments has its ), none closes before it opened, and every quote and comment is
    // closed.
    internal sealed record MySqlStatement(string Text, int Line, int Offset, int Start, IReadOnlyList<string> LeadingWords,
        IReadOnlySet<string> Names, bool HasAssignment, bool HasSemicolon, bool HasExecutableComment, bool HasUnknownCall,
        bool EndedBySemicolon = false, int LastUnknownCall = -1, bool BracketsMatch = true);

    // The two settings of the server's sql_mode that change how a script is read.
    internal sealed record MySqlScriptRules(bool BackslashEscapes, bool AnsiQuotes, bool IsMariaDb)
    {
        // sqlMode: @@sql_mode, a list with commas. ANSI_QUOTES is in the list by name also when the mode was set as ANSI.
        public static MySqlScriptRules From(string sqlMode, bool isMariaDb)
        {
            var modes = sqlMode.Split(',');
            return new MySqlScriptRules(
                BackslashEscapes: !modes.Contains("NO_BACKSLASH_ESCAPES", StringComparer.OrdinalIgnoreCase),
                AnsiQuotes: modes.Contains("ANSI_QUOTES", StringComparer.OrdinalIgnoreCase),
                IsMariaDb: isMariaDb);
        }
    }

    // Splits a script into its statements at the delimiter (a semicolon until a DELIMITER line says otherwise), so the provider
    // can run them one by one, as PostgresScriptSplitter does for PostgreSQL: one statement per round trip lets each result set
    // have its own row limit, and lets an error name the statement that failed.
    // The rules follow the mysql client, checked against the clients and the servers (spec, "Running scripts"; plan 2.10b). Where
    // the client and the server disagree we follow the server. The client's other commands (\G, source) are not supported.
    internal static class MySqlScriptSplitter
    {
        private const int LeadingWordCount = 4;
        private const string DelimiterCommand = "DELIMITER";

        // The server's white space: nothing else. A no-break space is part of a name, so never char.IsWhiteSpace or Trim().
        private static readonly char[] Blanks = [' ', '\t', '\n', '\v', '\f', '\r'];

        public static IReadOnlyList<MySqlStatement> Split(string script, MySqlScriptRules rules) => new Scanner(script, rules).Run();

        private static bool IsBlank(char c) => c is ' ' or (>= '\t' and <= '\r');

        // The same characters as IsBlank, for a text.
        private static string TrimBlanks(string text) => text.Trim(Blanks);

        // Letters, digits, _, $ and everything from U+0080 up, as the server reads a name.
        private static bool IsWordPart(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c >= '\u0080';

        private sealed class Scanner
        {
            private readonly string _script;
            private readonly MySqlScriptRules _rules;
            private readonly List<MySqlStatement> _statements = [];
            private string _delimiter = ";";
            private int _i;
            private int _line = 1;

            // State of the statement being read.
            private int _textStart = -1;     // first character after the previous split that isn't white space (comments count)
            private int _firstLine;          // line of the first significant character; 0 = none yet
            private int _firstAt;            // index of that character
            private bool _inExecutableComment;
            private List<string> _leadingWords = [];
            private HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
            private bool _hasAssignment;
            private bool _hasSemicolon;
            private bool _hasExecutableComment;
            private bool _hasUnknownCall;
            private int _lastUnknownCall = -1;
            // Open brackets, and whether one closed that wasn't open or a quote or comment stays open (BracketsMatch).
            private int _depth;
            private bool _unmatched;

            // The name just before the current position, for the bracket that may follow it. Null when it can't be a function's.
            private string? _callee;
            // A bare name that isn't after a dot: the only kind that can be one of the server's own functions.
            private bool _calleeIsBare;
            // Where that name ended, to tell a bracket directly after it from one after a blank.
            private int _calleeEnd;
            // The last character that is neither blank nor comment was a dot, so a number after it is a name (t1.2024).
            private bool _afterDot;

            public Scanner(string script, MySqlScriptRules rules)
            {
                _script = script;
                _rules = rules;
            }

            public IReadOnlyList<MySqlStatement> Run()
            {
                while (_i < _script.Length)
                {
                    Next();
                }
                // The script's end ends the last statement.
                EndStatement(_script.Length, bySemicolon: false);
                return _statements;
            }

            // At each position the first rule that fits wins.
            private void Next()
            {
                var c = _script[_i];

                // Rule 1: the delimiter. Not inside an executable comment, which the server reads as SQL, so a ; there is text.
                if (!_inExecutableComment && At(_delimiter))
                {
                    EndStatement(_i, bySemicolon: _delimiter == ";");
                    _i += _delimiter.Length;
                    return;
                }

                // Rule 2: white space. \n counts the line, so CRLF works.
                if (IsBlank(c))
                {
                    Advance(1);
                    return;
                }

                // Rule 3: DELIMITER, where a statement would begin. In the middle of a statement it is text.
                if (_firstLine == 0 && IsDelimiterCommand())
                {
                    ReadDelimiterCommand();
                    return;
                }

                if (_textStart < 0)
                {
                    _textStart = _i;
                }

                // Rule 4: a line comment. -- only before a blank, a control character or the end (5--1 is 6); the server
                // and the client disagree about control characters, and we follow the server.
                if (c == '#' || (c == '-' && At("--") && IsEndOfDashes(_i + 2)))
                {
                    while (_i < _script.Length && _script[_i] != '\n')
                    {
                        _i++;
                    }
                    return;
                }

                // Rule 5: an executable comment. Its content is read by these rules as part of the statement, so a */ inside a
                // string doesn't end it, and a ; doesn't split it (so /*!50003 CREATE PROCEDURE ... BEGIN ...; END */ works too).
                if (!_inExecutableComment && At("/*") && ExecutableCommentStart() is > 0 and var openLength)
                {
                    MarkSignificant();
                    _hasExecutableComment = true;
                    _inExecutableComment = true;
                    _i += openLength;
                    // The version number after the opening is not a word.
                    while (_i < _script.Length && char.IsAsciiDigit(_script[_i]))
                    {
                        _i++;
                    }
                    return;
                }

                // Rule 6: a plain comment. They don't nest, so one inside an executable comment ends at its first */.
                if (At("/*"))
                {
                    var close = _script.IndexOf("*/", _i + 2, StringComparison.Ordinal);
                    _unmatched |= close < 0;
                    Advance((close < 0 ? _script.Length : close + 2) - _i);
                    return;
                }

                MarkSignificant();

                if (_inExecutableComment && At("*/"))
                {
                    _inExecutableComment = false;
                    _i += 2;
                    return;
                }

                // Rule 7: a quoted text.
                if (c is '\'' or '"' or '`')
                {
                    ReadQuoted(c);
                    return;
                }

                // Rule 8: a word.
                if (IsWordPart(c))
                {
                    ReadWord();
                    return;
                }

                // Rule 9: anything else is part of the statement.
                if (At(":="))
                {
                    _hasAssignment = true;
                }
                if (c == ';')
                {
                    // Only under another delimiter or in an executable comment: otherwise rule 1 took it.
                    _hasSemicolon = true;
                }
                if (c == '(')
                {
                    _depth++;
                }
                else if (c == ')' && --_depth < 0)
                {
                    _unmatched = true;
                }
                if (c == '(' && _callee is not null && !MayBeBuiltIn())
                {
                    _hasUnknownCall = true;
                    _lastUnknownCall = _i - _textStart;
                }
                _callee = null;
                _afterDot = c == '.';
                _i++;
            }

            // The bracket directly after the name, or after blanks and comments: only a name of the server's own lists is safe.
            private bool MayBeBuiltIn() => _calleeIsBare && MySqlBuiltIns.MayPrecedeBracket(_callee!, directly: _calleeEnd == _i);

            private bool At(string text) => string.CompareOrdinal(_script, _i, text, 0, text.Length) == 0;

            private void MarkSignificant()
            {
                if (_firstLine == 0)
                {
                    _firstLine = _line;
                    _firstAt = _i;
                }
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

            private bool IsEndOfDashes(int index) => index >= _script.Length || _script[index] <= ' ' || _script[index] == '\u007f';

            // How long the opening of an executable comment is at the current position (/*! or, on MariaDB, /*M!), or 0.
            // MySQL reads /*M! as a plain comment.
            private int ExecutableCommentStart() => At("/*!") ? 3 : _rules.IsMariaDb && At("/*M!") ? 4 : 0;

            // A doubled quote stays inside. A backslash takes the next character with it, only when the mode has backslash
            // escapes, never in backticks, and not in " when it quotes names (ANSI_QUOTES).
            private void ReadQuoted(char quote)
            {
                var backslashEscapes = _rules.BackslashEscapes && quote != '`' && !(quote == '"' && _rules.AnsiQuotes);
                var start = _i + 1;
                Advance(1);
                while (_i < _script.Length)
                {
                    if (backslashEscapes && _script[_i] == '\\')
                    {
                        Advance(2);
                        continue;
                    }
                    if (_script[_i] == quote)
                    {
                        if (_i + 1 < _script.Length && _script[_i + 1] == quote)
                        {
                            _i += 2;
                            continue;
                        }
                        if (quote != '\'')
                        {
                            // In every mode, also a " that holds a string: a name that is too many only costs time.
                            _names.Add(_script[start.._i].Replace(new string(quote, 2), quote.ToString()));
                        }
                        _i++;
                        // A quoted name can be a function's; a string can't.
                        _callee = quote == '\'' ? null : "";
                        _calleeIsBare = false;
                        _calleeEnd = _i;
                        _afterDot = false;
                        return;
                    }
                    Advance(1);
                }
                // The end came first.
                _unmatched = true;
                _callee = null;
                _afterDot = false;
            }

            // It stops where the delimiter begins (end$$, and with go also gone).
            private void ReadWord()
            {
                var start = _i;
                do
                {
                    _i++;
                }
                while (_i < _script.Length && IsWordPart(_script[_i]) && (_inExecutableComment || !At(_delimiter)));

                var word = _script[start.._i];
                var afterDot = _afterDot;
                _afterDot = false;
                _callee = null;

                // A number is no name, except after a dot: t1.2024 is a table (a view can have an all-digit name).
                if (word.All(char.IsAsciiDigit) && !afterDot)
                {
                    return;
                }

                _callee = word;
                _calleeIsBare = !afterDot;
                _calleeEnd = _i;
                _names.Add(word);
                if (_leadingWords.Count < LeadingWordCount && !char.IsAsciiDigit(word[0]))
                {
                    _leadingWords.Add(word.ToUpperInvariant());
                }
            }

            // DELIMITER in any letter case, followed by white space or the end of the script.
            private bool IsDelimiterCommand() =>
                string.Compare(_script, _i, DelimiterCommand, 0, DelimiterCommand.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (_i + DelimiterCommand.Length == _script.Length || IsBlank(_script[_i + DelimiterCommand.Length]));

            // The argument is the first word after it on the line, or what is between the quotes if it starts with one. The rest of
            // the line is ignored and the line is never sent. All three errors come before anything has run.
            private void ReadDelimiterCommand()
            {
                var lineEnd = _script.IndexOf('\n', _i);
                if (lineEnd < 0)
                {
                    lineEnd = _script.Length;
                }

                var argument = TrimBlanks(_script[(_i + DelimiterCommand.Length)..lineEnd]);
                if (argument.Length > 0 && argument[0] is '\'' or '"' or '`')
                {
                    var close = argument.IndexOf(argument[0], 1);
                    if (close < 0)
                    {
                        // The clients disagree here (MariaDB's sends the line to the server, MySQL's takes the quote as part of the
                        // separator), so it is refused.
                        throw new InvalidScriptException($"DELIMITER with a quote that isn't closed (line {_line}).");
                    }
                    argument = argument[1..close];
                }
                else
                {
                    argument = argument.Split(Blanks, 2)[0];
                }

                if (argument.Length == 0)
                {
                    throw new InvalidScriptException($"DELIMITER without a separator (line {_line}): write it like DELIMITER $$.");
                }
                if (argument.Contains('\\'))
                {
                    throw new InvalidScriptException($"DELIMITER can't contain a backslash (line {_line}).");
                }

                _delimiter = argument;
                _i = lineEnd;
                // The comments before it are dropped with it.
                _textStart = -1;
            }

            private void EndStatement(int end, bool bySemicolon)
            {
                // Only blanks and comments: dropped.
                if (_firstLine != 0)
                {
                    _statements.Add(new MySqlStatement(
                        TrimBlanks(_script[_textStart..end]), _firstLine, _textStart, _firstAt - _textStart, _leadingWords.ToArray(), _names,
                        _hasAssignment, _hasSemicolon, _hasExecutableComment, _hasUnknownCall, bySemicolon, _lastUnknownCall,
                        BracketsMatch: !_unmatched && _depth == 0 && !_inExecutableComment));
                }
                _textStart = -1;
                _firstLine = 0;
                _firstAt = 0;
                _inExecutableComment = false;
                _leadingWords = [];
                _names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _hasAssignment = false;
                _hasSemicolon = false;
                _hasExecutableComment = false;
                _hasUnknownCall = false;
                _lastUnknownCall = -1;
                _depth = 0;
                _unmatched = false;
                _callee = null;
                _afterDot = false;
            }
        }
    }
}

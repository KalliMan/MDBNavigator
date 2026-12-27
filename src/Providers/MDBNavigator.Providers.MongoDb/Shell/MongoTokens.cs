namespace MDBNavigator.Providers.MongoDb
{
    // The tokens of one statement, one after the other, and the brackets that are open. Makes the errors too, for the message depends on
    // what stands at the place.
    internal sealed class MongoTokens
    {
        internal const string UnclosedText = "This text has no closing quote in its line.";
        internal const string UnclosedComment = "This comment has no end: \"*/\" is missing.";
        internal const string UnclosedRegex = "This \"/\" begins a regular expression, which has no closing \"/\" in its line. Nothing is divided here.";
        internal const string TemplateText = "A text is written in double or single quotes. Texts in backticks are JavaScript, which isn't run here.";
        internal const string Calculation = "Nothing is calculated here: write the value itself. Commands are read as data and never run as JavaScript.";
        internal const string CurlyQuote = "This isn't a quote that begins or ends a text. Write the plain ones, \" or '. Text that comes from a document or a chat often has others.";
        internal static readonly string TooDeep = $"There are more than {MongoScriptLimits.MaxDepth} brackets inside each other here.";

        private readonly string _script;
        private readonly int _end;
        private readonly Stack<MongoToken> _open = [];

        internal MongoTokens(string script, MongoStatementPlace place)
        {
            _script = script;
            _end = place.End;
            Current = MongoLexer.Next(script, place.Start, place.End);
        }

        internal MongoToken Current { get; private set; }

        internal string Text(MongoToken token) => _script[token.Start..token.End];

        internal ReadOnlySpan<char> Span(MongoToken token) => _script.AsSpan(token.Start, token.End - token.Start);

        internal MongoToken Take()
        {
            var token = Current;
            Current = MongoLexer.Next(_script, token.End, _end);
            return token;
        }

        internal bool TakeIf(char mark)
        {
            if (!Current.Is(mark))
            {
                return false;
            }
            Take();
            return true;
        }

        // What comes after Current. For messages, and for the few places where a name's meaning depends on it.
        internal MongoToken Peek() => MongoLexer.Next(_script, Current.End, _end);

        // Takes an opening bracket.
        internal MongoToken Open()
        {
            if (_open.Count == MongoScriptLimits.MaxDepth)
            {
                throw new MongoScriptException(TooDeep, Current.Start);
            }
            _open.Push(Current);
            return Take();
        }

        // Takes the closing bracket of the last Open. afterValue: as for Unexpected.
        internal MongoToken Close(char mark, bool afterValue = true)
        {
            if (!Current.Is(mark))
            {
                throw Unexpected($"\",\" or \"{mark}\" is missing here.", afterValue);
            }
            _open.Pop();
            return Take();
        }

        // The error at Current. expected: what should be there, a whole sentence. afterValue: a value has just ended, so an operator or a dot
        // is an attempt to calculate with it.
        internal MongoScriptException Unexpected(string expected, bool afterValue = false)
        {
            var message = Current.Kind switch
            {
                MongoTokenKind.End when _open.Count > 0 => $"This \"{_open.Peek().Mark}\" is never closed.",
                MongoTokenKind.UnclosedText => UnclosedText,
                MongoTokenKind.UnclosedComment => UnclosedComment,
                MongoTokenKind.Regex or MongoTokenKind.UnclosedRegex when afterValue => Calculation,
                MongoTokenKind.UnclosedRegex => UnclosedRegex,
                MongoTokenKind.Template => TemplateText,
                MongoTokenKind.Mark when Current.Mark is '+' or '-' or '*' or '%' or '<' or '>' or '=' or '!' or '&' or '|' or '^' or '~' or '?' => Calculation,
                MongoTokenKind.Mark when IsCurlyQuote(Current.Mark) => CurlyQuote,
                MongoTokenKind.Mark when afterValue && Current.Mark is '.' or '(' or '[' => Calculation,
                _ => expected
            };
            return new MongoScriptException(message, Current.Kind == MongoTokenKind.End && _open.Count > 0 ? _open.Peek().Start : Current.Start);
        }

        // Every single and double quote that a word processor makes, the two of French, and the accent that is no quote at all.
        private static bool IsCurlyQuote(char c) => c is >= (char)0x2018 and <= (char)0x201F or (char)0x00AB or (char)0x00BB or (char)0x00B4;
    }
}

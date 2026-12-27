using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // Reads mongosh's literals into the driver's values. The text is data: nothing in it is ever run, looked up or calculated, so a name
    // is only something here when this class or MongoConstructors knows it.
    internal sealed class MongoValueReader
    {
        internal const string ValueExpected = "A value is missing here.";
        internal const string KeyExpected = "The name of a field is missing here.";
        internal const string ZeroInKey = "The name of a field can't have a zero character (U+0000) in it.";
        internal const string ComputedKey = "The name of a field is written as it is, or in quotes. A name in square brackets is JavaScript, which isn't run here.";
        internal const string Spread = "Three dots are JavaScript, which isn't run here. Write the fields or items themselves.";
        internal const string Undefined = "MongoDB has no undefined. Write null, or leave the field out.";
        internal const string FunctionValue = "Functions aren't run here. Commands are read as data and never run as JavaScript.";
        internal const string ServerSideJavaScript = " isn't available here: it runs JavaScript in the database server. The query and aggregation operators, such as $expr, do most of the same.";
        internal const string InternalOperator = " is an operator that MongoDB keeps for itself.";

        private static readonly HashSet<string> RunsJavaScript = ["$where", "$function", "$accumulator", "$code"];

        private readonly MongoTokens _tokens;

        internal MongoValueReader(MongoTokens tokens)
        {
            _tokens = tokens;
        }

        // The arguments of a call, from its ( to its ).
        internal List<MongoArgument> ReadArguments()
        {
            var arguments = new List<MongoArgument>();
            _tokens.Open();
            while (!_tokens.Current.Is(')'))
            {
                var offset = _tokens.Current.Start;
                var members = new List<int>();
                arguments.Add(new MongoArgument(ReadValue(members), offset, members));
                if (!_tokens.TakeIf(','))
                {
                    break;
                }
            }
            _tokens.Close(')');
            return arguments;
        }

        private BsonValue ReadValue(List<int>? members = null)
        {
            var token = _tokens.Current;
            switch (token.Kind)
            {
                case MongoTokenKind.Text:
                    _tokens.Take();
                    return MongoTexts.Read(_tokens.Span(token), token.Start);
                case MongoTokenKind.Number:
                    _tokens.Take();
                    return MongoNumbers.Read(_tokens.Span(token), isNegative: false, token.Start);
                case MongoTokenKind.Regex:
                    _tokens.Take();
                    return MongoTexts.ReadRegex(_tokens.Text(token), token.Start);
                case MongoTokenKind.Name:
                    return ReadName(_tokens.Take());
                case MongoTokenKind.Mark when token.Mark == '{':
                    return ReadDocument(members);
                case MongoTokenKind.Mark when token.Mark == '[':
                    return ReadArray(members);
                case MongoTokenKind.Mark when token.Mark == '-':
                    return ReadNegative();
                case MongoTokenKind.Mark when token.Mark == '.':
                    throw _tokens.Unexpected(Spread);
                case MongoTokenKind.Mark when token.Mark == '(':
                    throw _tokens.Unexpected(FunctionValue);
                default:
                    throw _tokens.Unexpected(ValueExpected);
            }
        }

        private BsonValue ReadNegative()
        {
            var minus = _tokens.Current;
            var number = _tokens.Peek();
            var name = number.Kind == MongoTokenKind.Name ? _tokens.Text(number) : "";
            if (number.Kind != MongoTokenKind.Number && name is not ("Infinity" or "NaN"))
            {
                throw _tokens.Unexpected(MongoTokens.Calculation);
            }
            _tokens.Take();
            _tokens.Take();
            return number.Kind == MongoTokenKind.Number ? MongoNumbers.Read(_tokens.Span(number), isNegative: true, minus.Start)
                : new BsonDouble(name == "NaN" ? double.NaN : double.NegativeInfinity);
        }

        private BsonValue ReadName(MongoToken token)
        {
            var name = _tokens.Text(token);
            switch (name)
            {
                case "true": return BsonBoolean.True;
                case "false": return BsonBoolean.False;
                case "null": return BsonNull.Value;
                case "Infinity": return new BsonDouble(double.PositiveInfinity);
                case "NaN": return new BsonDouble(double.NaN);
                case "undefined": throw new MongoScriptException(Undefined, token.Start);
                case "function" or "async": throw new MongoScriptException(FunctionValue, token.Start);
                case "new" when _tokens.Current.Kind == MongoTokenKind.Name:
                    var type = _tokens.Take();
                    MongoConstructors.Check(_tokens.Text(type), type.Start);
                    return MongoConstructors.Read(_tokens.Text(type), type.Start, isNew: true, _tokens.Current.Is('(') ? ReadArguments() : []);
            }
            if (_tokens.Current.Is('('))
            {
                // Before its arguments, whose own mistakes would hide that there is no such thing.
                MongoConstructors.Check(name, token.Start);
                return MongoConstructors.Read(name, token.Start, isNew: false, ReadArguments());
            }
            // mongosh takes these two without brackets, and the driver writes them so.
            if (name is "MinKey" or "MaxKey")
            {
                return MongoConstructors.Read(name, token.Start, isNew: false, []);
            }
            // x => …, Date.now(), db.films…
            if (_tokens.Current.Is('=') || _tokens.Current.Is('.') || _tokens.Current.Is('['))
            {
                throw new MongoScriptException(MongoTokens.Calculation, token.Start);
            }
            throw new MongoScriptException(MongoConstructors.IsKnown(name)
                ? $"{name} needs brackets, as in {MongoConstructors.UsageOf(name)}."
                : $"The name {MongoWords.Quoted(name)} stands for nothing here. A text needs quotes around it.", token.Start);
        }

        private BsonArray ReadArray(List<int>? items)
        {
            _tokens.Open();
            var array = new BsonArray();
            while (!_tokens.Current.Is(']'))
            {
                items?.Add(_tokens.Current.Start);
                array.Add(ReadValue());
                if (!_tokens.TakeIf(','))
                {
                    break;
                }
            }
            _tokens.Close(']');
            return array;
        }

        private BsonValue ReadDocument(List<int>? keys)
        {
            _tokens.Open();
            var document = new BsonDocument();
            // Where the first key of Extended JSON is, such as $oid.
            int? extended = null;
            while (!_tokens.Current.Is('}'))
            {
                var at = _tokens.Current;
                var key = ReadKey();
                if (document.Contains(key))
                {
                    // mongosh keeps the last one without a word: a condition is then missing, in a delete too.
                    throw new MongoScriptException($"The field {MongoWords.Quoted(key)} is there twice, and only one of them would count. "
                        + "Two conditions on one field go into one document, as in { year: { $gte: 2000, $lt: 2010 } }.", at.Start);
                }
                document.Add(key, ReadValue());
                keys?.Add(at.Start);
                if (extended is null && MongoExtendedJson.IsKey(key))
                {
                    extended = at.Start;
                }
                if (!_tokens.TakeIf(','))
                {
                    break;
                }
            }
            _tokens.Close('}');
            if (extended is not { } offset)
            {
                return document;
            }
            keys?.Clear();
            return MongoExtendedJson.Read(document, offset);
        }

        // With the : after it.
        private string ReadKey()
        {
            var token = _tokens.Current;
            var key = token.Kind switch
            {
                MongoTokenKind.Name => _tokens.Text(token),
                MongoTokenKind.Text => MongoTexts.Read(_tokens.Span(token), token.Start),
                // A whole number as JavaScript would write it again; 1.0 would be the key "1".
                MongoTokenKind.Number when _tokens.Text(token) is var number && number.All(char.IsAsciiDigit) && (number[0] != '0' || number == "0") => number,
                MongoTokenKind.Number => throw _tokens.Unexpected("Put quotes around this name of a field."),
                MongoTokenKind.Mark when token.Mark == '[' => throw _tokens.Unexpected(ComputedKey),
                MongoTokenKind.Mark when token.Mark == '.' => throw _tokens.Unexpected(Spread),
                _ => throw _tokens.Unexpected(KeyExpected)
            };
            if (key.Contains('\0'))
            {
                throw new MongoScriptException(ZeroInKey, token.Start);
            }
            // Wherever it is, for an expression can be in every corner of a filter, a pipeline or an index.
            if (RunsJavaScript.Contains(key))
            {
                throw new MongoScriptException(key + ServerSideJavaScript, token.Start, isRefusal: true);
            }
            // $_internalJsEmit runs JavaScript too, and nobody has to write any of them.
            if (key.StartsWith("$_internal", StringComparison.Ordinal))
            {
                throw new MongoScriptException(MongoWords.Quoted(key) + InternalOperator, token.Start, isRefusal: true);
            }
            _tokens.Take();
            if (!_tokens.TakeIf(':'))
            {
                throw _tokens.Current.Is('(') ? _tokens.Unexpected(FunctionValue)
                    : _tokens.Unexpected($"\":\" and a value are missing here, after the name of the field {MongoWords.Quoted(key)}.");
            }
            return key;
        }
    }
}

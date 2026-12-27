using MongoDB.Bson;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.MongoDb
{
    // Values and names as mongosh's commands are written, for the scripts of the tree. The opposite of MongoValueReader, which reads every
    // text from here back as exactly the same value (tested with random ones). Where MongoJson is for a cell, in Extended JSON, this is for
    // a person who goes on typing.
    // Nothing here throws. A value that the reader doesn't take (Code, undefined, a document nested too deeply) is written as mongosh would,
    // and MongoTreeScript finds out that the script can't run.
    internal static class MongoLiterals
    {
        // A document that fits in one line stays in one.
        private const int LineLength = 100;

        // More than the reader takes (MongoScriptLimits.MaxDepth), and few enough for the stack.
        private const int MaxDepth = 150;

        // In double quotes. What nobody sees, or what an editor changes (a line end, U+2028, a mark that turns the direction of the text), is
        // written as its number: the name in the script would look like another one.
        internal static string Text(string text)
        {
            var written = new StringBuilder(text.Length + 2).Append('"');
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                switch (c)
                {
                    case '"': written.Append("\\\""); break;
                    case '\\': written.Append("\\\\"); break;
                    case '\n': written.Append("\\n"); break;
                    case '\r': written.Append("\\r"); break;
                    case '\t': written.Append("\\t"); break;
                    default:
                        var length = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
                        if (IsHidden(CharUnicodeInfo.GetUnicodeCategory(text, i), c))
                        {
                            foreach (var unit in text.AsSpan(i, length))
                            {
                                written.Append(CultureInfo.InvariantCulture, $"\\u{(int)unit:x4}");
                            }
                        }
                        else
                        {
                            written.Append(text, i, length);
                        }
                        i += length - 1;
                        break;
                }
            }
            return written.Append('"').ToString();
        }

        // Every blank but the ordinary one, too. U+FFFD: what bytes that are no text are read as.
        private static bool IsHidden(UnicodeCategory category, char c) => c == (char)0xFFFD || (c != ' ' && category is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator or UnicodeCategory.Surrogate
            or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned);

        // The name of a field: title, $match, "a b". __proto__ isn't a field in JavaScript, with or without quotes; here it is one.
        internal static string Key(string name) => name.Length > 0 && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$') ? name : Text(name);

        // used: what is in the line already. indent: that line's.
        // Ends early when the text is longer than a script may be: MongoTreeScript doesn't show such a one.
        internal static void Write(BsonValue value, StringBuilder text, int indent, int used, int depth = 0)
        {
            if (text.Length > MongoScriptLimits.MaxScriptLength)
            {
                return;
            }
            if (OneLine(value, LineLength - used) is { } line)
            {
                text.Append(line);
                return;
            }
            if (depth > MaxDepth)
            {
                text.Append('…');
                return;
            }
            if (value is BsonDocument document)
            {
                WriteLines('{', '}', document.ElementCount, i => (Key(document.GetElement(i).Name) + ": ", document[i]), text, indent, depth);
            }
            else
            {
                var items = (BsonArray)value;
                WriteLines('[', ']', items.Count, i => ("", items[i]), text, indent, depth);
            }
        }

        // For a command in a message, whatever its length.
        internal static string InOneLine(BsonValue value) => OneLine(value, int.MaxValue)!;

        // Each part in a line of its own.
        internal static void WriteLines(char open, char close, int count, Func<int, (string Before, BsonValue Value)> part, StringBuilder text, int indent, int depth = 0)
        {
            text.Append(open).Append('\n');
            for (var i = 0; i < count && text.Length <= MongoScriptLimits.MaxScriptLength; i++)
            {
                var (before, value) = part(i);
                text.Append(' ', indent + 2).Append(before);
                Write(value, text, indent + 2, indent + 2 + before.Length, depth + 1);
                text.Append(i < count - 1 ? ",\n" : "\n");
            }
            text.Append(' ', indent).Append(close);
        }

        // Null for a document or list that is longer.
        private static string? OneLine(BsonValue value, int maxLength)
        {
            if (value is not (BsonDocument or BsonArray))
            {
                return Simple(value);
            }
            var line = new StringBuilder();
            return Fits(value, line, maxLength) ? line.ToString() : null;
        }

        // Stops at maxLength, so it never goes deeper than that either: every level has its brackets.
        private static bool Fits(BsonValue value, StringBuilder line, int maxLength)
        {
            if (value is BsonDocument document)
            {
                line.Append(document.ElementCount == 0 ? "{" : "{ ");
                for (var i = 0; i < document.ElementCount; i++)
                {
                    line.Append(i == 0 ? "" : ", ").Append(Key(document.GetElement(i).Name)).Append(": ");
                    if (line.Length > maxLength || !Fits(document[i], line, maxLength))
                    {
                        return false;
                    }
                }
                line.Append(document.ElementCount == 0 ? "}" : " }");
            }
            else if (value is BsonArray items)
            {
                line.Append('[');
                for (var i = 0; i < items.Count; i++)
                {
                    line.Append(i == 0 ? "" : ", ");
                    if (line.Length > maxLength || !Fits(items[i], line, maxLength))
                    {
                        return false;
                    }
                }
                line.Append(']');
            }
            else
            {
                line.Append(Simple(value));
            }
            return line.Length <= maxLength;
        }

        private static string Simple(BsonValue value) => value switch
        {
            BsonString text => Text(text.Value),
            BsonBoolean flag => flag.Value ? "true" : "false",
            BsonNull => "null",
            BsonInt32 number => number.Value.ToString(CultureInfo.InvariantCulture),
            // In quotes: JavaScript would read the number as a double first.
            BsonInt64 number => FormattableString.Invariant($"NumberLong(\"{number.Value}\")"),
            BsonDouble number => Double(number.Value),
            BsonDecimal128 number => $"NumberDecimal(\"{number.Value}\")",
            BsonObjectId id => $"ObjectId(\"{id.Value}\")",
            BsonDateTime date => Date(date.MillisecondsSinceEpoch),
            BsonRegularExpression expression => Regex(expression),
            BsonBinaryData binary => MongoCellValue.UuidOf(binary) is { } uuid ? $"UUID(\"{uuid}\")"
                : FormattableString.Invariant($"BinData({(int)binary.SubType}, \"{Convert.ToBase64String(binary.Bytes)}\")"),
            BsonTimestamp timestamp => FormattableString.Invariant($"Timestamp({(uint)timestamp.Timestamp}, {(uint)timestamp.Increment})"),
            BsonMinKey => "MinKey()",
            BsonMaxKey => "MaxKey()",
            // The reader refuses the rest.
            BsonJavaScript code => $"Code({Text(code.Code)})",
            BsonUndefined => "undefined",
            _ => $"{value.BsonType}({Text(value.ToString() ?? "")})"
        };

        // A plain 5 is an int, as in mongosh.
        private static string Double(double number)
        {
            var text = double.IsPositiveInfinity(number) ? "Infinity" : double.IsNegativeInfinity(number) ? "-Infinity" : number.ToString("R", CultureInfo.InvariantCulture);
            return MongoNumbers.FromDouble(number) is BsonDouble ? text : $"Double({text})";
        }

        private static string Date(long milliseconds)
            => MongoCellValue.DateOf(milliseconds) is { } date
                ? $"ISODate(\"{date.ToString(date.Millisecond == 0 ? "yyyy-MM-ddTHH:mm:ssZ" : "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)}\")"
                : FormattableString.Invariant($"new Date({milliseconds})");

        // As /^a/i where the reader makes the same of it. Not of an empty one, which would be a comment, nor of one with a "/".
        private static string Regex(BsonRegularExpression expression)
        {
            var (pattern, options) = (expression.Pattern, expression.Options);
            if (options.All("ims".Contains))
            {
                var literal = $"/{pattern}/{options}";
                return pattern.Length > 0 && !pattern.Contains('/') && Text(pattern).Length - 2 == pattern.Length + pattern.Count(c => c == '\\') + pattern.Count(c => c == '"')
                    && MongoLexer.Next(literal, 0, literal.Length) is { Kind: MongoTokenKind.Regex } token && token.End == literal.Length ? literal
                    : $"RegExp({Text(pattern)}{(options.Length > 0 ? $", \"{options}\"" : "")})";
            }
            // x and the older ones have no literal.
            return $"{{ $regularExpression: {{ pattern: {Text(pattern)}, options: {Text(options)} }} }}";
        }
    }
}

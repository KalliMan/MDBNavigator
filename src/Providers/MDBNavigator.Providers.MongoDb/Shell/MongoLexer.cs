using System.Globalization;

namespace MDBNavigator.Providers.MongoDb
{
    // Cuts a script into JavaScript's tokens, as far as mongosh's commands need them. The splitter and the reader of a statement both use
    // it, so they can't disagree about where a text or a comment ends.
    // It never throws and never looks back: every character is read once, however broken the script is. What is wrong with a token, the
    // reader says.
    internal static class MongoLexer
    {
        private const char NoBreakSpace = (char)0x00A0;
        private const char LineSeparator = (char)0x2028;
        private const char ParagraphSeparator = (char)0x2029;
        private const char ByteOrderMark = (char)0xFEFF;

        // The next token at or after from. end: where the script, or the statement, ends.
        internal static MongoToken Next(string script, int from, int end)
        {
            var at = from;
            var lineEnded = false;
            while (at < end)
            {
                var c = script[at];
                if (IsBlank(c))
                {
                    lineEnded |= IsLineEnd(c);
                    at++;
                }
                else if (c == '/' && at + 1 < end && script[at + 1] == '/')
                {
                    while (at < end && !IsLineEnd(script[at]))
                    {
                        at++;
                    }
                }
                else if (c == '/' && at + 1 < end && script[at + 1] == '*')
                {
                    var close = script.IndexOf("*/", at + 2, end - at - 2, StringComparison.Ordinal);
                    if (close < 0)
                    {
                        return new MongoToken(MongoTokenKind.UnclosedComment, at, end, AfterLineEnd: lineEnded);
                    }
                    for (; at < close + 2; at++)
                    {
                        lineEnded |= IsLineEnd(script[at]);
                    }
                }
                else
                {
                    return Read(script, at, end) with { AfterLineEnd = lineEnded };
                }
            }
            return new MongoToken(MongoTokenKind.End, end, end, AfterLineEnd: lineEnded);
        }

        private static MongoToken Read(string script, int start, int end)
        {
            var c = script[start];
            if (c is '"' or '\'')
            {
                return Quoted(script, start, end);
            }
            if (c == '`')
            {
                return Template(script, start, end);
            }
            // Never a division: nothing is calculated here.
            if (c == '/')
            {
                return Regex(script, start, end);
            }
            if (IsNameStart(c))
            {
                return new MongoToken(MongoTokenKind.Name, start, EndOfName(script, start, end));
            }
            if (char.IsAsciiDigit(c) || (c == '.' && start + 1 < end && char.IsAsciiDigit(script[start + 1])))
            {
                return new MongoToken(MongoTokenKind.Number, start, EndOfNumber(script, start, end));
            }
            return new MongoToken(MongoTokenKind.Mark, start, start + 1, c);
        }

        private static MongoToken Quoted(string script, int start, int end)
        {
            var at = start + 1;
            while (at < end && script[at] is not ('\n' or '\r'))
            {
                if (script[at] == script[start])
                {
                    return new MongoToken(MongoTokenKind.Text, start, at + 1);
                }
                at += script[at] == '\\' ? EscapeLength(script, at, end) : 1;
            }
            return new MongoToken(MongoTokenKind.UnclosedText, start, at);
        }

        // A backslash and what it escapes; a line end after it (which is \r\n on Windows) goes on with the text in the next line.
        private static int EscapeLength(string script, int at, int end)
            => Math.Min(end - at, at + 2 < end && script[at + 1] == '\r' && script[at + 2] == '\n' ? 3 : 2);

        private static MongoToken Template(string script, int start, int end)
        {
            var at = start + 1;
            while (at < end && script[at] != '`')
            {
                at += script[at] == '\\' ? 2 : 1;
            }
            return new MongoToken(MongoTokenKind.Template, start, Math.Min(at + 1, end));
        }

        // A / inside [...] doesn't end it.
        private static MongoToken Regex(string script, int start, int end)
        {
            var at = start + 1;
            var inClass = false;
            while (at < end && !IsLineEnd(script[at]))
            {
                var c = script[at];
                if (c == '/' && !inClass)
                {
                    return new MongoToken(MongoTokenKind.Regex, start, EndOfName(script, at + 1, end));
                }
                inClass = c == '[' || (inClass && c != ']');
                at += c == '\\' && at + 1 < end && !IsLineEnd(script[at + 1]) ? 2 : 1;
            }
            // To the line's end, and not just the /: the next / in the line would search the same characters again.
            return new MongoToken(MongoTokenKind.UnclosedRegex, start, at);
        }

        private static int EndOfName(string script, int start, int end)
        {
            var at = start;
            while (at < end && IsNamePart(script[at]))
            {
                at++;
            }
            return at;
        }

        // Generous: 1.5e+3, 0xFF, 5n, but also 12ab, which MongoNumbers refuses as a whole.
        private static int EndOfNumber(string script, int start, int end)
        {
            var isHex = start + 1 < end && script[start] == '0' && script[start + 1] is 'x' or 'X';
            var at = start;
            while (at < end && (IsNamePart(script[at]) || script[at] == '.'
                || (!isHex && script[at] is '+' or '-' && script[at - 1] is 'e' or 'E')))
            {
                at++;
            }
            return at;
        }

        internal static bool IsLineEnd(char c) => c is '\n' or '\r' or LineSeparator or ParagraphSeparator;

        // JavaScript's white space. Pasted text often has no-break spaces.
        private static bool IsBlank(char c)
            => c is ' ' or (>= '\t' and <= '\r') or NoBreakSpace or LineSeparator or ParagraphSeparator or ByteOrderMark
                || (c > NoBreakSpace && char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator);

        private static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c is '_' or '$' || (c > NoBreakSpace && char.IsLetter(c));

        private static bool IsNamePart(char c)
            => IsNameStart(c) || char.IsAsciiDigit(c) || (c > NoBreakSpace && char.GetUnicodeCategory(c)
                is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.DecimalDigitNumber);
    }
}

using MongoDB.Bson;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.MongoDb
{
    // What a text and a regular expression stand for.
    internal static class MongoTexts
    {
        internal const string BadEscape = "After \"\\x\" two hexadecimal digits are needed, after \"\\u\" four, or one to six in braces.";
        internal const string OctalEscape = "A backslash with a digit isn't read. Write the character as \\x and two hexadecimal digits.";
        internal const string HalfCharacter = "This text has half of a character in it (a surrogate without its other half), which MongoDB can't store.";
        internal const string ZeroInPattern = "A regular expression can't have a zero character (U+0000) in it.";
        internal const string BadFlags = "A regular expression can have the flags i (upper and lower case alike), m (^ and $ at every line) and s (a dot is also a line end), each once.";

        // token: the text with its quotes. offset: where it is in the script.
        internal static string Read(ReadOnlySpan<char> token, int offset)
        {
            var inner = token[1..^1];
            var text = inner.Contains('\\') ? Unescape(inner, offset + 1) : inner.ToString();
            return IsWhole(text) ? text : throw new MongoScriptException(HalfCharacter, offset);
        }

        // Without half characters: the driver throws on them when it is too late for a place.
        internal static bool IsWhole(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsSurrogate(text[i]) && !(char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[++i])))
                {
                    return false;
                }
            }
            return true;
        }

        // JavaScript's escapes. Another character after a backslash is that character ("\d" is "d").
        private static string Unescape(ReadOnlySpan<char> text, int offset)
        {
            var result = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] != '\\')
                {
                    result.Append(text[i]);
                    continue;
                }
                var escape = i;
                var c = text[++i];
                switch (c)
                {
                    case 'n': result.Append('\n'); break;
                    case 't': result.Append('\t'); break;
                    case 'r': result.Append('\r'); break;
                    case 'b': result.Append('\b'); break;
                    case 'f': result.Append('\f'); break;
                    case 'v': result.Append('\v'); break;
                    // The text goes on in the next line.
                    case '\r' when i + 1 < text.Length && text[i + 1] == '\n': i++; break;
                    case not '\0' when MongoLexer.IsLineEnd(c): break;
                    case '0' when i + 1 == text.Length || !char.IsAsciiDigit(text[i + 1]): result.Append('\0'); break;
                    case >= '0' and <= '9': throw new MongoScriptException(OctalEscape, offset + escape);
                    case 'x' or 'u':
                        result.Append(Coded(text[(i + 1)..], c, out var length) ?? throw new MongoScriptException(BadEscape, offset + escape));
                        i += length;
                        break;
                    default: result.Append(c); break;
                }
            }
            return result.ToString();
        }

        // After \x or \u: the character, and how many characters of the text it took. A \u can be half of one; the other half follows.
        private static string? Coded(ReadOnlySpan<char> text, char kind, out int length)
        {
            var braces = kind == 'u' && text.Length > 0 && text[0] == '{';
            var close = braces ? text.IndexOf('}') : -1;
            var digits = braces ? close < 0 ? [] : text[1..close] : text[..Math.Min(text.Length, kind == 'x' ? 2 : 4)];
            length = braces ? close + 1 : digits.Length;
            if (braces ? digits.Length is 0 or > 6 : digits.Length != (kind == 'x' ? 2 : 4))
            {
                return null;
            }
            // Its own check: HexNumber would take blanks too.
            foreach (var c in digits)
            {
                if (!char.IsAsciiHexDigit(c))
                {
                    return null;
                }
            }
            var code = int.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            return code <= char.MaxValue ? ((char)code).ToString() : code <= 0x10FFFF ? char.ConvertFromUtf32(code) : null;
        }

        // token: /pattern/flags.
        internal static BsonRegularExpression ReadRegex(string token, int offset)
        {
            var close = token.LastIndexOf('/');
            // "\/" is only how JavaScript writes a "/" there. Pairs, so that the second half of "\\" escapes nothing.
            var pattern = new StringBuilder(close);
            for (var i = 1; i < close; i++)
            {
                if (token[i] == '\\')
                {
                    i++;
                    if (token[i] != '/')
                    {
                        pattern.Append('\\');
                    }
                }
                pattern.Append(token[i]);
            }
            return Regex(pattern.ToString(), token[(close + 1)..], offset, offset + close + 1);
        }

        internal static BsonRegularExpression Regex(string pattern, string flags, int patternOffset, int flagsOffset)
        {
            if (pattern.Contains('\0'))
            {
                throw new MongoScriptException(ZeroInPattern, patternOffset);
            }
            if (!IsWhole(pattern))
            {
                throw new MongoScriptException(HalfCharacter, patternOffset);
            }
            // u is JavaScript's own affair: MongoDB always reads a pattern as Unicode.
            if (flags.Length > 4 || flags.Any(flag => flag is not ('i' or 'm' or 's' or 'u')) || flags.Distinct().Count() < flags.Length)
            {
                throw new MongoScriptException(BadFlags, flagsOffset);
            }
            return new BsonRegularExpression(pattern, flags.Replace("u", "", StringComparison.Ordinal));
        }
    }
}

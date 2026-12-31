using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Oracle
{
    // Where in a statement an error is. The server counts in bytes of its own character set (tried with four of them), from 0 for a whole
    // statement and from 1 for a line and its column. What isn't certain has no place: a wrong mark would be worse than none.
    internal static partial class OracleErrorPlace
    {
        private const string Utf8 = "AL32UTF8";
        // Oracle's old UTF-8, which writes a character outside the BMP as two halves of three bytes each.
        private const string OldUtf8 = "UTF8";

        // The first word isn't the beginning of any statement: the one error whose place is 0 and means it.
        private const int InvalidStatement = 900;

        // A placeholder without a value: the server names the first table after FROM (tried).
        private const int MissingValue = 1008;

        // While a statement runs, these have that place too: a loop of CONNECT BY, a text that is too long, and json_value's ERROR ON ERROR
        // (tried). There may be others.
        private static bool IsPlacedOnSomethingElse(int number) => number is 1436 or 1489 or 40441;

        // The numbers in a character set's name are the bits of a character: WE8MSWIN1252, US7ASCII, JA16SJIS.
        [GeneratedRegex(@"\A[A-Z]+[78](?![0-9])")]
        private static partial Regex OneBytePerCharacter();

        // The frames of an error's stack come from the inside to the outside. "at line 3", without a name, is an anonymous block. Only as the last
        // frame it is the user's own: before that it can be one that ran with EXECUTE IMMEDIATE, or a text that somebody raised, and a cursor
        // that fails while its rows are read has no frame of the block that returned it.
        [GeneratedRegex(@"^ORA-06512: at (?<unit>"".*"", )?line (?<line>[0-9]{1,9})\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
        private static partial Regex Frame();

        // The server cuts the stack after 31 frames (tried), and the user's own may then be missing.
        private const int MaxFrames = 30;

        // An index into statement.Text. bytes: the driver's ParseErrorOffset, 0 when the server names no place, as for a block that failed
        // while it ran. isReading: the block's results were being read, and it is over.
        internal static int? InText(OracleStatement statement, int number, int bytes, string message, string charset, bool isReading = false)
        {
            if (number == MissingValue)
            {
                return null;
            }
            var frames = Frame().Matches(message);
            if (bytes > 0)
            {
                // Also a query with a function of its own that fails inside it.
                return IsPlacedOnSomethingElse(number) || statement.Kind != OracleStatementKind.Block && frames.Any(frame => !frame.Groups["unit"].Success)
                    ? null
                    : IndexAt(statement.Text, 0, bytes, charset);
            }
            if (statement.Kind == OracleStatementKind.Block && !isReading)
            {
                return frames.Count is > 0 and <= MaxFrames && !frames[^1].Groups["unit"].Success
                    ? FirstOnLine(statement, int.Parse(frames[^1].Groups["line"].Value, CultureInfo.InvariantCulture))
                    : null;
            }
            return number == InvalidStatement ? 0 : null;
        }

        // The same from the statement's Offset in the script. What the app puts around an EXEC isn't the user's.
        internal static int FromOffset(OracleStatement statement, int index)
        {
            var length = statement.PrefixLength > 0
                ? statement.Text.Length - statement.PrefixLength - OracleScriptSplitter.ExecSuffix.Length
                : statement.Text.Length;
            return Math.Clamp(index - statement.PrefixLength, 0, length);
        }

        // Line and column of an index, both from 1, as the editor counts them.
        internal static (int Line, int Column) LineAndColumn(string script, int index)
        {
            var before = script.AsSpan(0, index);
            return (before.Count('\n') + 1, index - (before.LastIndexOf('\n') + 1) + 1);
        }

        // The character that begins so many bytes after start; null when that isn't certain or is beyond the text.
        internal static int? IndexAt(string text, int start, int bytes, string charset)
        {
            var isOneByte = OneBytePerCharacter().IsMatch(charset) && charset != OldUtf8;
            var index = start;
            while (bytes > 0 && index < text.Length)
            {
                // Half of a pair alone counts as the character that is sent for it, U+FFFD.
                Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var length);
                var size = rune.IsAscii || isOneByte ? 1
                    : charset == Utf8 ? rune.Utf8SequenceLength
                    : charset == OldUtf8 ? (rune.IsBmp ? rune.Utf8SequenceLength : 6)
                    // East Asian sets: one or two bytes, by a table that isn't here.
                    : 0;
                if (size == 0)
                {
                    return null;
                }
                bytes -= size;
                index += length;
            }
            return bytes == 0 ? index : null;
        }

        // Where a line of the text begins; the first one at start. Null when there are fewer.
        internal static int? LineStart(string text, int start, int line)
        {
            for (; line > 1; line--)
            {
                var end = text.IndexOf('\n', start);
                if (end < 0)
                {
                    return null;
                }
                start = end + 1;
            }
            return start;
        }

        private static int? FirstOnLine(OracleStatement statement, int line)
        {
            var text = statement.Text;
            if (LineStart(text, 0, line) is not { } index)
            {
                return null;
            }
            index = Math.Max(index, statement.PrefixLength);
            while (index < text.Length && char.IsWhiteSpace(text[index]) && text[index] != '\n')
            {
                index++;
            }
            return index;
        }
    }
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.MySql
{
    // Where in a statement a syntax error (1064) is. The server names it as the text from the word at fault to the end of what
    // it was sent: "... near 'frm t where id = 1' at line 2". So the place is found by that text. The line is of no use: MariaDB
    // doesn't count line breaks inside quotes, and sometimes names the line after the word.
    internal static partial class MySqlErrorPlace
    {
        // A text of this many bytes or more may be cut. MySQL cuts at 80, even inside a character; MariaDB after the last whole
        // character within 77, and adds "...".
        private const int MayBeCutFrom = 78;
        // So many characters at the end of a cut text aren't the script's.
        private const int UncertainEnd = 4;

        // What both servers take off the end of the text before they read it.
        private static readonly char[] DroppedAtTheEnd = [';', ' ', '\t', '\n', '\v', '\f', '\r'];

        // These run SQL that isn't in their own text (a string, a variable, a procedure's), and a SIGNAL can say anything.
        private static readonly string[] RunsOtherText = ["PREPARE", "EXECUTE", "CALL", "SIGNAL", "RESIGNAL"];

        // In any language of the server: the text is between the first and the last apostrophe, the line is the last number.
        [GeneratedRegex(@"\A[^']*'(.*)'[^'0-9]*[0-9]{1,9}[^'0-9]*\z", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
        private static partial Regex NearAndLine();

        // Null when the message names no place.
        internal static string? Near(string message) => NearAndLine().Match(message) is { Success: true } match ? match.Groups[1].Value : null;

        // An index into statement.Text, or null when the place isn't certain. For an empty text: where the server's input ended.
        internal static int? IndexIn(MySqlStatement statement, string message)
        {
            if (Near(message) is not { } near || MayBeAboutOtherText(statement, near) || statement.Text.Contains('\0'))
            {
                return null;
            }
            var (text, starts) = AsServerWrites(statement.Text.TrimEnd(DroppedAtTheEnd));

            if (Encoding.UTF8.GetByteCount(near) < MayBeCutFrom)
            {
                return text.EndsWith(near, StringComparison.Ordinal) ? starts[text.Length - near.Length] : null;
            }

            var known = near[..^UncertainEnd];
            var first = text.IndexOf(known, StringComparison.Ordinal);
            return first >= 0 && text.IndexOf(known, first + 1, StringComparison.Ordinal) < 0 ? starts[first] : null;
        }

        // Names, not only the leading word: under another DELIMITER a statement can hold several, and MariaDB has
        // SET STATEMENT ... FOR CALL. A CREATE of a routine only reads its body, and a body is full of these words; but a CALL may
        // follow it in the same text. Then a ; in the server's text tells: SQL in a string has none after its mistake.
        private static bool MayBeAboutOtherText(MySqlStatement statement, string near)
            => RunsOtherText.Any(statement.Names.Contains)
                && !(MySqlStatementRules.CreatesRoutine(statement) && (!statement.HasSemicolon || near.Contains(';')));

        // The server writes a character outside the BMP (an emoji) as one question mark. starts: where each character of the
        // result is in the original, and its end.
        private static (string Text, int[] Starts) AsServerWrites(string text)
        {
            var result = new StringBuilder(text.Length);
            var starts = new List<int>(text.Length + 1);
            for (var i = 0; i < text.Length; i++)
            {
                starts.Add(i);
                if (char.IsSurrogatePair(text, i))
                {
                    result.Append('?');
                    i++;
                }
                else
                {
                    result.Append(text[i]);
                }
            }
            starts.Add(text.Length);
            return (result.ToString(), starts.ToArray());
        }
    }
}

using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.MySql
{
    // A text as a MySQL literal that means the same in every sql_mode and survives an editor and the clipboard, for the review
    // script of Edit Data. A quote is doubled, which every mode reads as one quote. A backslash is an escape character unless the
    // mode has NO_BACKSLASH_ESCAPES, so it never stands inside the quotes. Neither do control characters and Unicode's line
    // separators: an editor changes line breaks (CR LF to LF) and may offer to remove U+2028. Those characters are written as
    // their UTF-8 bytes, CHAR(13, 10 USING utf8mb4), joined to the rest with CONCAT: 'one', CHAR(13, 10 USING utf8mb4), 'two'.
    // The app's connections use utf8mb4, so a plain literal is utf8mb4 too.
    internal static class MySqlSqlLiteral
    {
        internal static string For(string value)
        {
            if (!value.Any(IsSpecial))
            {
                return Quoted(value);
            }

            var pieces = new List<string>();
            var start = 0;
            while (start < value.Length)
            {
                var special = IsSpecial(value[start]);
                var end = start;
                while (end < value.Length && IsSpecial(value[end]) == special)
                {
                    end++;
                }
                var run = value[start..end];
                pieces.Add(special ? Bytes(run) : Quoted(run));
                start = end;
            }
            return pieces.Count == 1 ? pieces[0] : "CONCAT(" + string.Join(", ", pieces) + ")";
        }

        private static string Quoted(string text) => "'" + text.Replace("'", "''") + "'";

        // Characters outside the BMP are never special, so a run never splits a surrogate pair.
        private static bool IsSpecial(char c) => char.IsControl(c) || c is '\\' or '\u2028' or '\u2029';

        private static string Bytes(string run)
            => "CHAR(" + string.Join(", ", Encoding.UTF8.GetBytes(run).Select(b => b.ToString(CultureInfo.InvariantCulture))) + " USING utf8mb4)";
    }
}

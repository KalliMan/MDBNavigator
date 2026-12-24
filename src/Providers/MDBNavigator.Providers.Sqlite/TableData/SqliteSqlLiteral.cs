using System.Globalization;

namespace MDBNavigator.Providers.Sqlite
{
    // Values as SQL, for the review script of Edit Data. SQLite reads each as exactly the same value.
    internal static class SqliteSqlLiteral
    {
        // Each piece costs SQLite a level of nesting (it takes 1,000), and each makes the values of the statement shorter (SqliteValueLimit).
        private const int MaxPieces = 100;

        // Of char(...): SQLite's limit for a function's arguments is 1,000.
        private const int MaxCharacters = 500;

        // A quote is doubled; SQLite has no other escape. Control characters and Unicode's line separators are written with char(...): an
        // editor changes line breaks (CR LF to LF) and may offer to remove U+2028, and SQLite ends a script at a zero character. A text with
        // many of them, one with many lines, is written as a JSON text, which has escapes.
        internal static string Text(string value) => Text(value, false, out _);

        // asJson: also a text with few of them. cost: how many values the literal adds to those that share the statement's
        // memory, as SqliteValueLimit counts them.
        internal static string Text(string value, bool asJson, out int cost)
        {
            cost = 0;
            var pieces = new List<string>();
            var start = 0;
            while (start < value.Length)
            {
                if (pieces.Count == (asJson ? 1 : MaxPieces))
                {
                    cost = 1;
                    return "json_extract(" + Quoted("\"" + string.Concat(value.Select(InJson)) + "\"") + ", '$')";
                }
                var special = IsSpecial(value[start]);
                var end = start;
                while (end < value.Length && IsSpecial(value[end]) == special && !(special && end - start == MaxCharacters))
                {
                    end++;
                }
                var run = value[start..end];
                // The ||, and the call of char.
                cost += (start > 0 ? 1 : 0) + (special ? 1 : 0);
                pieces.Add(special ? "char(" + string.Join(", ", run.Select(c => ((int)c).ToString(CultureInfo.InvariantCulture))) + ")" : Quoted(run));
                start = end;
            }
            return pieces.Count == 0 ? "''" : pieces.Count == 1 ? pieces[0] : "(" + string.Join(" || ", pieces) + ")";
        }

        private static string Quoted(string text) => "'" + text.Replace("'", "''") + "'";

        private static string InJson(char c) => c switch
        {
            '"' => "\\\"",
            '\\' => "\\\\",
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            _ when IsSpecial(c) => "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture),
            _ => c.ToString()
        };

        internal static string Blob(ReadOnlySpan<byte> value) => "x'" + Convert.ToHexString(value) + "'";

        // A text whose bytes aren't UTF-8. Only right in a file that keeps its texts in UTF-8.
        internal static string TextOfBytes(ReadOnlySpan<byte> value) => $"CAST({Blob(value)} AS TEXT)";

        internal static string Integer(long value) => value.ToString(CultureInfo.InvariantCulture);

        // The shortest digits that are the same number, with a point or an exponent: without them it would be an integer. SQLite reads a number
        // that is too large as infinity, which has no literal of its own.
        internal static string Real(double value)
        {
            if (double.IsInfinity(value))
            {
                return value > 0 ? "9e999" : "-9e999";
            }
            var text = value.ToString("R", CultureInfo.InvariantCulture);
            return text.AsSpan().IndexOfAny('.', 'E') >= 0 ? text : text + ".0";
        }

        // Characters outside the BMP are never special, so a run never splits a surrogate pair.
        private static bool IsSpecial(char c) => char.IsControl(c)
            || char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
    }
}

using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // A text as an Oracle literal that survives an editor and the clipboard, for the review script of Edit Data. A quote is doubled. Control
    // characters and Unicode's line separators never stand inside the quotes: an editor changes line breaks (CR LF to LF) and may offer to
    // remove U+2028. They are written with CHR or UNISTR and joined: 'one' || CHR(13) || CHR(10) || 'two'.
    internal static class OracleSqlLiteral
    {
        // A literal has room for 4,000 bytes, and a character takes at most 3 for each UTF-16 unit.
        internal const int MaxPiece = 1000;
        // What is joined as texts, before it becomes a CLOB, has the same room, and a CLOB can't be joined with hundreds of pieces (ORA-01489, tried: a CLOB of
        // 200 ordinary lines failed). So each group of pieces is a CLOB of its own.
        private const int MaxGroup = 1300;

        // national: for a column in the national character set. large: for a CLOB or NCLOB. isUnicode: the server's own character set has every
        // character; when it hasn't, the script's text would lose some on its way, and a national text writes them with UNISTR.
        internal static string For(string value, bool national, bool large, bool isUnicode)
        {
            var pieces = new List<string>();
            var groups = new List<string>();
            var inGroup = 0;
            var start = 0;
            while (start < value.Length)
            {
                var special = IsSpecial(value[start], national, isUnicode);
                var end = start;
                while (end < value.Length && IsSpecial(value[end], national, isUnicode) == special && end - start < (special ? 100 : MaxPiece))
                {
                    end++;
                }
                // Not between the two halves of a character outside the BMP.
                if (end < value.Length && char.IsHighSurrogate(value[end - 1]) && end - start > 1)
                {
                    end--;
                }
                var run = value[start..end];
                if (large && inGroup + run.Length > MaxGroup)
                {
                    groups.Add(Group(pieces, national));
                    pieces.Clear();
                    inGroup = 0;
                }
                inGroup += run.Length;
                pieces.Add(special ? Codes(run, national) : (national ? "N'" : "'") + run.Replace("'", "''") + "'");
                start = end;
            }
            if (pieces.Count == 0)
            {
                pieces.Add("''");
            }
            return large ? string.Join(" || ", groups.Append(Group(pieces, national))) : string.Join(" || ", pieces);
        }

        private static string Group(List<string> pieces, bool national) => $"{(national ? "TO_NCLOB" : "TO_CLOB")}({string.Join(" || ", pieces)})";

        private static bool IsSpecial(char c, bool national, bool isUnicode)
            => char.IsControl(c) || c is '\u2028' or '\u2029' || (national && !isUnicode && !char.IsAscii(c));

        private static string Codes(string run, bool national)
        {
            if (run.All(char.IsAscii))
            {
                return string.Join(" || ", run.Select(c => string.Create(CultureInfo.InvariantCulture, $"{(national ? "NCHR" : "CHR")}({(int)c})")));
            }
            var codes = new StringBuilder();
            foreach (var c in run)
            {
                codes.Append('\\').Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
            return national ? $"UNISTR('{codes}')" : $"TO_CHAR(UNISTR('{codes}'))";
        }
    }
}

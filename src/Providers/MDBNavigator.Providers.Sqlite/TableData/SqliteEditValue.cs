using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace MDBNavigator.Providers.Sqlite
{
    // What SQLite makes of a value that is written into a column, by the column's declared type.
    internal enum SqliteAffinity { None, Text, Integer, Real }

    internal enum SqliteValueKind { Integer, Real, Text, InvalidText, Blob }

    // A value with its own type, never NULL. Text: of a text. Bytes: of a blob, or of a text that isn't UTF-8.
    internal sealed record SqliteValue(SqliteValueKind Kind, long Integer = 0, double Real = 0, string Text = "", byte[]? Bytes = null)
    {
        // As SQL, and at the same time a form that no other value has.
        internal string Literal => Kind switch
        {
            SqliteValueKind.Integer => SqliteSqlLiteral.Integer(Integer),
            SqliteValueKind.Real => SqliteSqlLiteral.Real(Real),
            SqliteValueKind.Blob => SqliteSqlLiteral.Blob(Bytes),
            SqliteValueKind.InvalidText => SqliteSqlLiteral.TextOfBytes(Bytes),
            _ => SqliteSqlLiteral.Text(Text)
        };
    }

    // The text that the Edit Data tab shows and sends for a value (docs/specs/sqlite.md, decision 18). A value has a type of its own in
    // SQLite, whatever its column is declared as, and the tab has only one text for it. So the text says the type where the column doesn't:
    //   x'00FF'                 a blob, in every column
    //   CAST(x'61E9' AS TEXT)   a text whose bytes aren't UTF-8, in every column
    //   5  5.0  1E+20  9e999    in a column for numbers, or without a type: an integer, and real numbers (the last one is infinity)
    //   abc                     a text
    //   '5'                     a text that would be one of the others without its quotes; quotes inside are doubled. In a column with a type,
    //                           quotes that aren't needed for that are part of the text: 'tis' is 'tis' there
    // Read(column, Show(column, value)) is the value again, for every value the column can hold. What Read refuses is what SQLite would
    // change without a word: a number with more digits than it keeps, a text that it would turn into a number.
    internal static class SqliteEditValue
    {
        private static readonly Regex BlobForm = new(@"^[xX]'((?:[0-9A-Fa-f]{2})*)'\z", RegexOptions.CultureInvariant);
        private static readonly Regex BytesForm = new(@"^CAST\(x'((?:[0-9A-Fa-f]{2})*)' AS TEXT\)\z", RegexOptions.CultureInvariant);
        private static readonly Regex QuotedForm = new(@"^'((?:[^']|'')*)'\z", RegexOptions.CultureInvariant);
        internal static readonly Regex Number = new(@"^[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z", RegexOptions.CultureInvariant);

        // What SQLite skips around a number in a text.
        private static readonly char[] Blanks = [' ', '\t', '\n', '\v', '\f', '\r'];

        // The rule of https://sqlite.org/datatype3.html#determination_of_column_affinity, in its order. INTEGER and NUMERIC do the same with a
        // value. isStrict: a STRICT table has a type ANY, which keeps everything.
        internal static SqliteAffinity AffinityOf(string declaredType, bool isStrict)
        {
            return Has("INT") ? SqliteAffinity.Integer
                : Has("CHAR") || Has("CLOB") || Has("TEXT") ? SqliteAffinity.Text
                : declaredType.Length == 0 || Has("BLOB") || (isStrict && declaredType.Equals("ANY", StringComparison.OrdinalIgnoreCase)) ? SqliteAffinity.None
                : Has("REAL") || Has("FLOA") || Has("DOUB") ? SqliteAffinity.Real
                : SqliteAffinity.Integer;

            bool Has(string part) => declaredType.Contains(part, StringComparison.OrdinalIgnoreCase);
        }

        // ---- Showing ----

        internal static string Show(SqliteEditColumn column, SqliteValue value)
        {
            if (value.Kind != SqliteValueKind.Text)
            {
                return value.Literal;
            }
            // Asked of Read itself, so the two can't differ.
            var (read, _) = Read(column, value.Text);
            return read is { Kind: SqliteValueKind.Text } && read.Text == value.Text ? value.Text : Quoted(value.Text);
        }

        private static string Quoted(string text) => "'" + text.Replace("'", "''") + "'";

        // ---- Reading ----

        // The value, or what is wrong with the text, for the user: the end of a sentence, without the value.
        internal static (SqliteValue? Value, string? Problem) Read(SqliteEditColumn column, string text)
        {
            if (HasHalfCharacter(text))
            {
                return (null, "it has half of a character in it");
            }
            if (BlobForm.Match(text) is { Success: true } blob)
            {
                return (new(SqliteValueKind.Blob, Bytes: Convert.FromHexString(blob.Groups[1].ValueSpan)), null);
            }
            if (BytesForm.Match(text) is { Success: true } bytes)
            {
                var content = Convert.FromHexString(bytes.Groups[1].ValueSpan);
                return Utf8.IsValid(content) ? AsText(column, Encoding.UTF8.GetString(content))
                    // As Latin-1 each byte is a character, so what SQLite would take for a number can still be seen.
                    : column.IsUtf8 ? AsText(column, Encoding.Latin1.GetString(content), new(SqliteValueKind.InvalidText, Bytes: content))
                    : (null, "this file doesn't keep its texts in UTF-8, so the bytes would be other characters");
            }
            if (QuotedForm.Match(text) is { Success: true } quoted)
            {
                var content = quoted.Groups[1].Value.Replace("''", "'");
                // Without a type the quotes always say "a text". Elsewhere they only do where the text inside would be something else.
                return column.Affinity != SqliteAffinity.None && Read(column, content).Value is { Kind: SqliteValueKind.Text } plain && plain.Text == content
                    ? (new(SqliteValueKind.Text, Text: text), null) : AsText(column, content);
            }
            return column.Affinity switch
            {
                SqliteAffinity.Text => (new(SqliteValueKind.Text, Text: text), null),
                SqliteAffinity.None => ReadUntyped(text),
                _ => ReadNumber(column, text)
            };
        }

        // Quoted, or given as bytes, so the user wants a text. A column for numbers makes a number of it all the same.
        // value: when it isn't the text itself.
        private static (SqliteValue?, string?) AsText(SqliteEditColumn column, string text, SqliteValue? value = null)
            => column.Affinity is SqliteAffinity.Integer or SqliteAffinity.Real && BecomesANumber(text)
                ? (null, $"a column of the type {column.TypeName} doesn't keep a number as a text")
                : (value ?? new(SqliteValueKind.Text, Text: text), null);

        // Digits with a zero in front are a code more often than a number (00501, a postcode), and SQLite would drop the zero.
        private static readonly Regex LeadingZero = new(@"^[+-]?0[0-9]", RegexOptions.CultureInvariant);

        // The names of types for numbers, as whole words.
        private static readonly Regex NumberType = new(@"\b(?:U?(?:TINY|SMALL|MEDIUM|BIG|LONG|HUGE)?INT(?:EGER)?[0-9]*|REAL|FLOAT[0-9]*|FLOATING|DOUBLE|(?:BIG)?NUM(?:ERIC|BER)?|(?:BIG)?DEC(?:IMAL)?[0-9]*|BOOL(?:EAN)?)\b",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex RealPart = new("REAL|FLOA|DOUB", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // Whether the type's words say that the column is for numbers. SQLite makes numbers of the texts in many others too: by its rule for all
        // types it doesn't know (STRING, DATE, MONEY, ENUM), and because it finds INT in POINT and INTERVAL. There a number that would be written in
        // another way (1.0 becomes 1) may have been meant as a text. What stands in parentheses isn't the type's name: "enum('int', 'real')".
        // For real numbers the part of a word by which SQLite finds them is enough: BINARY_DOUBLE, DECFLOAT, LONGREAL. Such a column shows 5 as 5.0.
        internal static bool IsDeclaredForNumbers(string declaredType)
        {
            var type = declaredType.Split('(')[0];
            return NumberType.IsMatch(type) || RealPart.IsMatch(type);
        }

        private static string CantBeText(SqliteEditColumn column) => $"SQLite can't keep digits as a text in a column of the type {column.TypeName}";

        // Whether SQLite makes a number of this text in a column for numbers. It reads a text only as far as the first zero character.
        internal static bool BecomesANumber(string text) => Number.IsMatch(text.Split('\0')[0].Trim(Blanks));

        // Without a type SQLite keeps what it is given, so a number must be written the way it will be shown again. 007, 5.10 or 1e5 could be meant
        // as either, and one of the two would be lost.
        private static (SqliteValue?, string?) ReadUntyped(string text)
        {
            if (!Number.IsMatch(text))
            {
                return (new(SqliteValueKind.Text, Text: text), null);
            }
            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer) && SqliteSqlLiteral.Integer(integer) == text)
            {
                return (new(SqliteValueKind.Integer, Integer: integer), null);
            }
            var real = double.Parse(text, CultureInfo.InvariantCulture);
            if (SqliteSqlLiteral.Real(real) == text)
            {
                return (new(SqliteValueKind.Real, Real: real), null);
            }
            return (null, "in this column it could be a number or a text. Write a number as it is shown (5, 5.0, 1E+20), a text in quotes ('007')");
        }

        private static (SqliteValue?, string?) ReadNumber(SqliteEditColumn column, string text)
        {
            if (LeadingZero.IsMatch(text) && Number.IsMatch(text))
            {
                return (null, $"SQLite would keep it as a number, without the zeros in front. If a number is meant, write it without them; {CantBeText(column)}");
            }
            var (value, problem) = ReadAnyNumber(column, text);
            return value is not null && value.Kind != SqliteValueKind.Text && value.Literal != text && !IsDeclaredForNumbers(column.DeclaredType)
                ? (null, $"SQLite would keep it as a number, written in another way. If a number is meant, write it as this tab shows it (5, 5.5, 1E+20); {CantBeText(column)}")
                : (value, problem);
        }

        // Also for an import (SqliteImportColumn): the number, when SQLite keeps all of its digits, or a text that isn't one.
        internal static (SqliteValue? Value, string? Problem) ReadAnyNumber(SqliteEditColumn column, string text)
        {
            if (!Number.IsMatch(text))
            {
                // SQLite keeps a text in such a column, but not one that is a number with something around it.
                return BecomesANumber(text) ? (null, "it is a number with blanks around it or a zero character after it, and SQLite would keep only the number") : (new(SqliteValueKind.Text, Text: text), null);
            }
            if (column.Affinity == SqliteAffinity.Integer
                && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
            {
                return (new(SqliteValueKind.Integer, Integer: integer), null);
            }

            var real = double.Parse(text, CultureInfo.InvariantCulture);
            if (double.IsInfinity(real))
            {
                return SqliteSqlLiteral.Real(real) == text ? (new(SqliteValueKind.Real, Real: real), null)
                    : (null, "the number is too large");
            }
            var kept = Digits(SqliteSqlLiteral.Real(real));
            var typed = Digits(text);
            if (kept.Digits == "0" && typed.Digits != "0")
            {
                return (null, "the number is too close to 0");
            }
            if (kept != typed)
            {
                return (null, column.Affinity == SqliteAffinity.Integer && typed.Exponent >= 0
                    ? "SQLite keeps whole numbers up to 9223372036854775807 exactly, larger ones with about 16 digits, and the value has more"
                    : "SQLite keeps about 16 significant digits, and the value has more");
            }
            // SQLite makes an integer of a whole number here, and in a column for real numbers it keeps no minus in front of 0.
            if (column.Affinity == SqliteAffinity.Integer && real == Math.Floor(real) && Math.Abs(real) < 9223372036854775808.0)
            {
                return (new(SqliteValueKind.Integer, Integer: (long)real), null);
            }
            return (new(SqliteValueKind.Real, Real: real == 0 ? 0 : real), null);
        }

        // The significant digits and the power of ten of the last one: 120 is ("12", 1), -0.05 is ("-5", -2), 0 is ("0", 0). As MySqlEditValue's,
        // but for an exponent of any length.
        private static (string Digits, long Exponent) Digits(string text)
        {
            var negative = text.StartsWith('-');
            text = text.TrimStart('+', '-');
            var exponent = 0L;
            var e = text.IndexOfAny(['e', 'E']);
            if (e >= 0)
            {
                // One that long.Parse can't read is as good as this one: no number that large or small is kept anyway.
                exponent = long.TryParse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var given) ? Math.Clamp(given, -1_000_000_000, 1_000_000_000)
                    : text[e + 1] == '-' ? -1_000_000_000 : 1_000_000_000;
                text = text[..e];
            }
            var point = text.IndexOf('.');
            if (point >= 0)
            {
                exponent -= text.Length - point - 1;
                text = text.Remove(point, 1);
            }
            text = text.TrimStart('0');
            var trimmed = text.TrimEnd('0');
            exponent += text.Length - trimmed.Length;
            return trimmed.Length == 0 ? ("0", 0) : ((negative ? "-" : "") + trimmed, exponent);
        }

        private static bool HasHalfCharacter(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(text[i]))
                {
                    return true;
                }
            }
            return false;
        }
    }
}

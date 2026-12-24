using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.SqlServer
{
    // A value's text as the Edit Data tab sends it, made into the one text SQL Server reads back as exactly that value, or
    // refused. SQL Server's own conversions change values without a word: '' becomes 0 or 1900-01-01, '1,5' as money
    // becomes 15, decimals and fractions of a second are rounded, a date and time is read by the session's language, text
    // after a uniqueidentifier is dropped. So only what a value's own type holds exactly goes to the server.
    // The messages never repeat the value: they can reach the log.
    internal static partial class SqlServerEditValue
    {
        // The text to send, or the reason why the value can't be saved as it was typed (one of the two is null).
        internal static (string? Text, string? Problem) Read(SqlServerEditColumn column, string value) => column.Kind switch
        {
            SqlServerEditKind.Integer => Integer(column, value.Trim()),
            SqlServerEditKind.Decimal => Decimal(column, value.Trim(), column.Precision, column.Scale),
            SqlServerEditKind.Money => Decimal(column, value.Trim(), column.BaseType == "money" ? 19 : 10, 4),
            SqlServerEditKind.Float or SqlServerEditKind.Real => Float(column, value.Trim()),
            SqlServerEditKind.Bit => Bit(value.Trim()),
            SqlServerEditKind.Date => Date(value.Trim()),
            SqlServerEditKind.Time => Time(column, value.Trim()),
            SqlServerEditKind.DateTime or SqlServerEditKind.SmallDateTime or SqlServerEditKind.DateTime2
                or SqlServerEditKind.DateTimeOffset => DateAndTime(column, value.Trim()),
            SqlServerEditKind.Guid => Guid.TryParseExact(value.Trim(), "D", out var guid)
                ? (guid.ToString("D").ToUpperInvariant(), null)
                : (null, "a uniqueidentifier is written like 6F9619FF-8B86-D011-B42D-00C04FC964FF"),
            SqlServerEditKind.UnicodeText => UnicodeText(column, value),
            SqlServerEditKind.AnsiText => AnsiText(column, value),
            SqlServerEditKind.Xml => (value, null),
            // Only as a key value: a binary column can't be changed.
            SqlServerEditKind.Bytes or SqlServerEditKind.HierarchyId => Hex().IsMatch(value) ? (value, null) : (null, "it isn't written as 0x…"),
            _ => (null, "values of this type are not edited here")
        };

        // Whether only the server can say what becomes of the value: characters above ASCII in a char, varchar or text
        // column depend on the code page of its collation (SqlServerTableEditor.CheckCodePagesAsync).
        internal static bool NeedsCodePageCheck(SqlServerEditColumn column, string value)
            => column.Kind == SqlServerEditKind.AnsiText && value.Any(c => c > 127);

        // Half of a character outside the BMP, or U+FFFD, which stands for anything that couldn't be read.
        internal static bool IsUnclear(string? value)
            => value is not null && (value.Contains((char)0xFFFD) || value.EnumerateRunes().Any(rune => rune == Rune.ReplacementChar));

        // value: a parameter's name or a literal (the result of Read). To be stored in the column.
        internal static string Assigned(SqlServerEditColumn column, string value) => column.Kind switch
        {
            // SQL Server has no implicit conversion from text to money.
            SqlServerEditKind.Money => $"CONVERT({column.Type}, {value})",
            // Style 121: read the same whatever the session's language and DATEFORMAT.
            SqlServerEditKind.Date or SqlServerEditKind.Time or SqlServerEditKind.DateTime or SqlServerEditKind.SmallDateTime
                or SqlServerEditKind.DateTime2 or SqlServerEditKind.DateTimeOffset => $"CONVERT({column.Type}, {value}, 121)",
            // Style 1 keeps white space between elements, which SQL Server drops otherwise. (AsText writes it as it is.)
            SqlServerEditKind.Xml => $"CONVERT(xml, {value}, 1)",
            _ => value
        };

        // Finds the row by a key column. The plain comparison first: it uses the primary key's index, and it converts the
        // value, never the column. Where the server calls two different values equal (texts that differ in case, accents or
        // trailing blanks; one moment in two time zones), the second comparison is exact.
        internal static string KeyCondition(SqlServerEditColumn column, string value, int length) => column.Kind switch
        {
            SqlServerEditKind.UnicodeText => $"{column.Quoted} = {value} AND {Unchanged(column, value, length)}",
            // In the column's code page: without COLLATE it would be the database's, and N'ж' would become '?'.
            SqlServerEditKind.AnsiText => $"{column.Quoted} = CONVERT(varchar(8000), {Collated(column, value)}) AND {Unchanged(column, value, length)}",
            SqlServerEditKind.DateTimeOffset => $"{column.Quoted} = {Assigned(column, value)} AND {Unchanged(column, value, length)}",
            _ => Unchanged(column, value, length)
        };

        // The column still has this value, exactly. length: the value's length in UTF-16 units.
        internal static string Unchanged(SqlServerEditColumn column, string value, int length)
        {
            switch (column.Kind)
            {
                case SqlServerEditKind.UnicodeText or SqlServerEditKind.AnsiText or SqlServerEditKind.Xml:
                    // BIN2 compares character by character, except that it ignores blanks at the end: hence the length.
                    var text = column.Kind == SqlServerEditKind.UnicodeText && column.BaseType != "ntext" ? column.Quoted : AsText(column);
                    return string.Create(CultureInfo.InvariantCulture, $"{text} = {value} COLLATE Latin1_General_BIN2 AND DATALENGTH({text}) = {length * 2}");
                case SqlServerEditKind.DateTimeOffset:
                    // Its bytes hold the offset too; the plain comparison is of the moment alone.
                    return $"CONVERT(varbinary(16), {column.Quoted}) = CONVERT(varbinary(16), {Assigned(column, value)})";
                case SqlServerEditKind.Bytes:
                    // SQL Server ignores zero bytes at the end when it compares.
                    return string.Create(CultureInfo.InvariantCulture, $"{column.Quoted} = CONVERT(varbinary(8000), {value}, 1) AND DATALENGTH({column.Quoted}) = {(length / 2) - 1}");
                case SqlServerEditKind.HierarchyId:
                    return $"{column.Quoted} = CONVERT(hierarchyid, CONVERT(varbinary(892), {value}, 1))";
                default:
                    return $"{column.Quoted} = {Assigned(column, value)}";
            }
        }

        // The column's value as text, as it is shown and compared. xml with style 1: white space between elements is written
        // as it is, not as &#x20;.
        internal static string AsText(SqlServerEditColumn column)
            => $"CONVERT(nvarchar(max), {column.Quoted}{(column.Kind == SqlServerEditKind.Xml ? ", 1" : "")})";

        // The collation's name comes from the catalog, and is a plain word.
        internal static string Collated(SqlServerEditColumn column, string value) => $"{value} COLLATE {column.Collation}";

        // ---- Numbers ----

        private static (string?, string?) Integer(SqlServerEditColumn column, string value)
        {
            var (min, max) = column.BaseType switch
            {
                "tinyint" => (0m, 255m),
                "smallint" => (short.MinValue, short.MaxValue),
                "int" => (int.MinValue, int.MaxValue),
                _ => ((decimal)long.MinValue, (decimal)long.MaxValue)
            };
            return WholeNumber().IsMatch(value)
                && decimal.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                && number >= min && number <= max
                ? (number.ToString(CultureInfo.InvariantCulture), null)
                : (null, string.Create(CultureInfo.InvariantCulture, $"{column.BaseType} takes a whole number from {min} to {max}"));
        }

        // Up to 38 digits, more than a .NET decimal holds, so as text: 5 for decimal(10,2) becomes 5.00.
        private static (string?, string?) Decimal(SqlServerEditColumn column, string value, int precision, int scale)
        {
            var match = PlainNumber().Match(value);
            if (!match.Success)
            {
                return (null, $"{column.Type} takes a number with a point for the decimals and nothing else in it, like 1234.5");
            }
            var whole = match.Groups["whole"].Value.TrimStart('0');
            var fraction = match.Groups["fraction"].Value.TrimEnd('0');
            if (fraction.Length > scale)
            {
                return (null, $"{column.Type} keeps {Count(scale, "decimal place")}, and the value has more");
            }
            if (whole.Length > precision - scale)
            {
                return (null, $"{column.Type} has room for {Count(precision - scale, "digit")} before the point, and the value has more");
            }
            var sign = match.Groups["sign"].Value == "-" && whole.Length + fraction.Length > 0 ? "-" : "";
            return ($"{sign}{(whole.Length == 0 ? "0" : whole)}{(scale == 0 ? "" : "." + fraction.PadRight(scale, '0'))}", null);
        }

        // float and real hold the nearest binary number. The value is taken when the number they hold is the one that was
        // typed, as it will be shown; with more digits than they keep it would come back as another one.
        private static (string?, string?) Float(SqlServerEditColumn column, string value)
        {
            var isReal = column.Kind == SqlServerEditKind.Real;
            if (!FloatNumber().IsMatch(value))
            {
                return (null, $"{column.BaseType} takes a number with a point for the decimals, like 1234.5 or 1.5E-10");
            }
            double number = isReal ? float.Parse(value, CultureInfo.InvariantCulture) : double.Parse(value, CultureInfo.InvariantCulture);
            // SQL Server has no infinity and no numbers closer to zero than these.
            if (double.IsInfinity(number) || (Math.Abs(number) < (isReal ? MinReal : MinFloat) && SignificantDigits(value).Digits.Length > 0))
            {
                return (null, $"the number is too large or too close to zero for {column.BaseType}");
            }
            var shown = isReal ? ((float)number).ToString("R", CultureInfo.InvariantCulture) : number.ToString("R", CultureInfo.InvariantCulture);
            if (SignificantDigits(shown) != SignificantDigits(value))
            {
                return (null, $"{column.BaseType} keeps about {(isReal ? "7" : "15")} digits and would change the value; write fewer digits");
            }
            // SQL Server doesn't read every text as the nearest number (checked: '7E22' and '38215114941865100' become the
            // one next to it). It does when few digits stand without an exponent, zeros at the end counted too. Otherwise
            // all the digits a number has: 17, or 9 for real, whose text is read as a float first.
            var few = !shown.Contains('E') && shown.Count(char.IsAsciiDigit) <= (isReal ? 6 : 15);
            return (few ? shown : number.ToString(isReal ? "E8" : "E16", CultureInfo.InvariantCulture), null);
        }

        private const double MinFloat = 2.2250738585072014E-308;
        private const double MinReal = 1.17549435E-38;

        // 0.00120 and 1.2E-3 are the same number: its sign, its digits without zeros around them, and where the point is.
        private static (bool Negative, string Digits, int Exponent) SignificantDigits(string number)
        {
            var match = FloatNumber().Match(number);
            var fraction = match.Groups["fraction"].Value;
            var digits = (match.Groups["whole"].Value + fraction).TrimStart('0');
            _ = int.TryParse(match.Groups["exponent"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent);
            exponent += digits.Length - fraction.Length;
            digits = digits.TrimEnd('0');
            return digits.Length == 0 ? (false, "", 0) : (match.Groups["sign"].Value == "-", digits, exponent);
        }

        private static (string?, string?) Bit(string value) => value.ToUpperInvariant() switch
        {
            "1" or "TRUE" => ("1", null),
            "0" or "FALSE" => ("0", null),
            _ => (null, "bit takes true or false (or 1 or 0)")
        };

        // ---- Dates and times ----

        private static (string?, string?) Date(string value)
            => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                ? (value, null)
                : (null, "a date is written like 2026-01-22");

        private static (string?, string?) Time(SqlServerEditColumn column, string value)
        {
            var match = TimeOfDay().Match(value);
            if (!match.Success || !IsTime(match))
            {
                return (null, "a time is written like 15:19:01.785");
            }
            var problem = FractionProblem(column, match);
            return problem is null ? (TimeText(match, column.Scale), null) : (null, problem);
        }

        private static (string?, string?) DateAndTime(SqlServerEditColumn column, string value)
        {
            var hasOffset = column.Kind == SqlServerEditKind.DateTimeOffset;
            var match = Moment().Match(value);
            if (!match.Success || Date(match.Groups["date"].Value).Item1 is null || !IsTime(match))
            {
                return (null, hasOffset
                    ? "a datetimeoffset is written like 2026-01-22 15:19:01.785 +01:00"
                    : $"a {column.BaseType} is written like 2026-01-22 15:19:01");
            }
            var offset = match.Groups["offset"].Value;
            if (hasOffset && !IsOffset(offset))
            {
                return (null, "a datetimeoffset needs its offset from UTC, between -14:00 and +14:00, like 2026-01-22 15:19:01 +01:00");
            }
            if (!hasOffset && offset.Length > 0)
            {
                return (null, $"{column.BaseType} has no time zone, so the offset would be lost");
            }
            if (FractionProblem(column, match) is { } problem)
            {
                return (null, problem);
            }
            var time = TimeText(match, column.Kind == SqlServerEditKind.DateTime ? 3 : column.Kind == SqlServerEditKind.SmallDateTime ? 0 : column.Scale);
            return ($"{match.Groups["date"].Value} {time}{(hasOffset ? " " + (offset is "Z" or "-00:00" ? "+00:00" : offset) : "")}", null);
        }

        private static bool IsTime(Match match)
            => Part(match, "hour") < 24 && Part(match, "minute") < 60 && Part(match, "second") < 60;

        private static bool IsOffset(string offset)
            => offset == "Z" || (offset.Length == 6 && Number(offset[1..3]) * 60 + Number(offset[4..]) <= 14 * 60 && Number(offset[4..]) < 60);

        // What the type would round away.
        private static string? FractionProblem(SqlServerEditColumn column, Match match)
        {
            var fraction = match.Groups["fraction"].Value.TrimEnd('0');
            switch (column.Kind)
            {
                case SqlServerEditKind.SmallDateTime:
                    return Part(match, "second") > 0 || fraction.Length > 0 ? "smalldatetime keeps no seconds" : null;
                case SqlServerEditKind.DateTime:
                    return fraction.Length > 3 || fraction.PadRight(3, '0')[2] is not ('0' or '3' or '7')
                        ? "datetime keeps time in steps of .000, .003 and .007 seconds" : null;
                default:
                    return fraction.Length > column.Scale ? $"{column.Type} keeps {Count(column.Scale, "digit")} of a second's fraction, and the value has more" : null;
            }
        }

        private static string TimeText(Match match, int scale)
            => $"{match.Groups["hour"].Value.PadLeft(2, '0')}:{match.Groups["minute"].Value.PadLeft(2, '0')}:{match.Groups["second"].Value.PadLeft(2, '0')}"
                + (scale == 0 ? "" : "." + match.Groups["fraction"].Value.TrimEnd('0').PadRight(scale, '0'));

        // 0 for a part that isn't there (a date without a time is midnight).
        private static int Part(Match match, string name) => Number(match.Groups[name].Value);

        private static int Number(string digits) => digits.Length == 0 ? 0 : int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);

        // ---- Text ----

        private static (string?, string?) UnicodeText(SqlServerEditColumn column, string value)
            => column.BaseType != "ntext" && column.MaxBytes >= 0 && value.Length * 2 > column.MaxBytes
                ? (null, TooLong(column, value.Length, "character"))
                : (value, null);

        private static (string?, string?) AnsiText(SqlServerEditColumn column, string value)
        {
            if (!column.KeepsTrailingBlanks && value.EndsWith(' '))
            {
                return (null, "the column keeps no blanks at the end of a value (it was made with ANSI_PADDING OFF)");
            }
            // A character above ASCII takes one byte or more, which only the server knows.
            return !NeedsCodePageCheck(column, value) && column.BaseType != "text" && column.MaxBytes >= 0 && value.Length > column.MaxBytes
                ? (null, TooLong(column, value.Length, "character"))
                : (value, null);
        }

        // bytes, sameText: what SQL Server makes of the value in the column's code page. null when it fits and stays the same.
        internal static string? CodePageProblem(SqlServerEditColumn column, int bytes, bool sameText)
            => !sameText ? $"some of its characters don't exist in the column's character set (collation {column.Collation})"
                : column.BaseType != "text" && column.MaxBytes >= 0 && bytes > column.MaxBytes ? TooLong(column, bytes, "byte")
                : null;

        private static string TooLong(SqlServerEditColumn column, int length, string unit)
            => $"it has {Count(length, unit)}, more than {column.Type} has room for";

        private static string Count(int count, string what)
            => string.Create(CultureInfo.InvariantCulture, $"{(count == 0 ? "no" : count)} {what}{(count == 1 ? "" : "s")}");

        [GeneratedRegex(@"^[+-]?[0-9]+\z")]
        private static partial Regex WholeNumber();

        [GeneratedRegex(@"^(?<sign>[+-]?)(?=\.?[0-9])(?<whole>[0-9]*)(\.(?<fraction>[0-9]*))?\z")]
        private static partial Regex PlainNumber();

        [GeneratedRegex(@"^(?<sign>[+-]?)(?=\.?[0-9])(?<whole>[0-9]*)(\.(?<fraction>[0-9]*))?([eE](?<exponent>[+-]?[0-9]{1,4}))?\z")]
        private static partial Regex FloatNumber();

        [GeneratedRegex(@"^(?<hour>[0-9]{1,2}):(?<minute>[0-9]{2})(:(?<second>[0-9]{2})(\.(?<fraction>[0-9]{1,9}))?)?\z")]
        private static partial Regex TimeOfDay();

        [GeneratedRegex(@"^(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})([ T](?<hour>[0-9]{1,2}):(?<minute>[0-9]{2})(:(?<second>[0-9]{2})(\.(?<fraction>[0-9]{1,9}))?)?)?( ?(?<offset>Z|[+-][0-9]{2}:[0-9]{2}))?\z")]
        private static partial Regex Moment();

        [GeneratedRegex(@"^0x([0-9A-Fa-f]{2})*\z")]
        private static partial Regex Hex();
    }
}

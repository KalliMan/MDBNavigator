using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.MySql
{
    // Text: the value in the form the tab shows it, the same for one value however it was typed; null when the text can't be saved
    // as typed, and then Problem says why, for the user (it never repeats the value).
    internal readonly record struct MySqlEditText(string? Text, string? Problem);

    // Which text a column takes, and how a value is written and compared in SQL. Pure, so it has unit tests.
    // In strict mode, which an apply has (MySqlTableEditor), the server refuses a value that doesn't fit: a text too long or with a
    // character its character set doesn't have, a number out of range, a date that doesn't exist, a member a set doesn't have,
    // JSON that isn't. What it changes without an error is refused here (measured on both servers): a number with a
    // point or an exponent in a whole-number column ('12.5' is 13), digits that decimal(10,2) or a fraction of a second rounds
    // away (MySQL rounds, MariaDB cuts), a time in a date column, a year of two digits ('26' is 2026, '0' is 2000), a bit
    // written as text ('5' is the byte 53), an enum member in other letters ('A' is 'a') or as its number ('3' is the third), the
    // digits a float or double doesn't keep, white space at the end of a text (a char loses its blanks, and any text what doesn't
    // fit), a decimal of more than 81 digits, and in MySQL's json long numbers and members with the same name.
    // A NULL for a column that doesn't allow it is refused by MySqlTableEdits.
    internal static class MySqlEditValue
    {
        private static readonly Regex Integer = new(@"^-?[0-9]+\z", RegexOptions.CultureInvariant);
        private static readonly Regex Decimal = new(@"^(-?)([0-9]*)(?:\.([0-9]*))?\z", RegexOptions.CultureInvariant);
        internal static readonly Regex Real = new(@"^[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]{1,4})?\z", RegexOptions.CultureInvariant);
        private static readonly Regex Year = new(@"^(?:0|[0-9]{4})\z", RegexOptions.CultureInvariant);
        private static readonly Regex Date = new(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.CultureInvariant);
        private static readonly Regex DateTime = new(@"^([0-9]{4}-[0-9]{2}-[0-9]{2})(?: ([0-9]{2}:[0-9]{2}:[0-9]{2})(?:\.([0-9]{1,6}))?)?\z", RegexOptions.CultureInvariant);
        private static readonly Regex Time = new(@"^(-?)([0-9]{2,3}):([0-9]{2}):([0-9]{2})(?:\.([0-9]{1,6}))?\z", RegexOptions.CultureInvariant);
        private static readonly Regex Hex = new(@"^0x((?:[0-9A-Fa-f]{2})*)\z", RegexOptions.CultureInvariant);

        internal static MySqlEditText Read(MySqlEditColumn column, string text) => column.Kind switch
        {
            MySqlEditKind.Integer or MySqlEditKind.Bit => Integer.IsMatch(text) && (column.Kind == MySqlEditKind.Integer || text[0] != '-')
                ? new(WholeNumber(text), null)
                : new(null, column.Kind == MySqlEditKind.Bit
                    ? "a bit value is written as its number, in decimal digits"
                    : "a whole number is written in digits, with a minus sign in front when it is negative"),
            MySqlEditKind.Decimal => ReadDecimal(column, text),
            MySqlEditKind.Float or MySqlEditKind.Double => ReadReal(column, text),
            MySqlEditKind.Year => Year.IsMatch(text)
                ? new(text is "0" or "0000" ? "0" : text, null)
                : new(null, "a year is written with four digits, or 0"),
            MySqlEditKind.Date => Date.IsMatch(text) ? new(text, null) : new(null, "a date is written 2026-01-22"),
            MySqlEditKind.DateTime or MySqlEditKind.Timestamp => ReadDateTime(column, text),
            MySqlEditKind.Time => ReadTime(column, text),
            MySqlEditKind.Enum => column.Members.Contains(text, StringComparer.Ordinal)
                ? new(text, null)
                : new(null, "it isn't one of the column's values, written exactly as they are defined"),
            MySqlEditKind.Set => ReadSet(column, text),
            MySqlEditKind.Binary => Hex.Match(text) is { Success: true } hex
                ? new("0x" + hex.Groups[1].Value.ToUpperInvariant(), null)
                : new(null, "binary data is written 0x and two hex digits for each byte"),
            _ when HasHalfCharacter(text) => new(null, "it has half of a character (a lone UTF-16 surrogate)"),
            MySqlEditKind.Text => ReadText(column, text),
            MySqlEditKind.Json => ReadJson(text),
            _ => new(text, null)
        };

        // Without leading zeros; -0 is 0.
        private static string WholeNumber(string text)
        {
            var negative = text[0] == '-';
            var digits = (negative ? text[1..] : text).TrimStart('0');
            return digits.Length == 0 ? "0" : (negative ? "-" : "") + digits;
        }

        // As the server shows it: with exactly the column's decimal places.
        private static MySqlEditText ReadDecimal(MySqlEditColumn column, string text)
        {
            var match = Decimal.Match(text);
            if (!match.Success || match.Groups[2].Length + match.Groups[3].Length == 0)
            {
                return new(null, "a number is written in digits with a point, without thousands separators or an exponent");
            }
            var whole = match.Groups[2].Value.TrimStart('0');
            // A decimal has at most 65 digits. The server refuses what doesn't fit, except a number of more than 81 digits: it makes
            // that the largest decimal, which decimal(65,0) then takes, without an error.
            if (whole.Length > 65 - column.Scale)
            {
                return new(null, $"it has more digits than {column.TypeName} has room for");
            }
            var fraction = match.Groups[3].Value;
            if (fraction.Length > column.Scale && fraction[column.Scale..].Any(c => c != '0'))
            {
                return new(null, column.Scale == 0
                    ? $"{column.TypeName} keeps no decimal places, and the value has some"
                    : string.Create(CultureInfo.InvariantCulture, $"{column.TypeName} keeps {column.Scale} decimal places, and the value has more"));
            }
            fraction = fraction.Length > column.Scale ? fraction[..column.Scale] : fraction.PadRight(column.Scale, '0');
            var number = (whole.Length == 0 ? "0" : whole) + (column.Scale > 0 ? "." + fraction : "");
            var isZero = number.All(c => c is '0' or '.');
            return new((match.Groups[1].Length > 0 && !isZero ? "-" : "") + number, null);
        }

        // Shown as the shortest text that gives the same float or double. A typed number must be exactly that number, or the
        // server would keep another one: 0.1 is fine for a float (it is the float nearest to 0.1), 0.123456789 isn't.
        private static MySqlEditText ReadReal(MySqlEditColumn column, string text)
        {
            if (!Real.IsMatch(text))
            {
                return new(null, "a number is written in digits with a point and maybe an exponent (1.5E-7), without thousands separators");
            }
            var isFloat = column.Kind == MySqlEditKind.Float;
            var shortest = isFloat
                ? float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) is var f && float.IsFinite(f) ? f.ToString("R", CultureInfo.InvariantCulture) : null
                : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) is var d && double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : null;
            if (shortest is null)
            {
                return new(null, $"it is too large for {column.TypeName}");
            }
            if (shortest.TrimStart('-') == "0" && Digits(text).Digits != "0")
            {
                return new(null, $"it is too close to 0 for {column.TypeName}");
            }
            if (!SameNumber(text, shortest))
            {
                return new(null, isFloat
                    ? "float keeps about 7 significant digits, and the value has more"
                    : "double keeps about 16 significant digits, and the value has more");
            }
            if (column.FixedDecimals is int places && Digits(shortest).Exponent < -places)
            {
                return new(null, string.Create(CultureInfo.InvariantCulture, $"{column.TypeName} keeps {places} decimal places, and the value has more"));
            }
            return new(shortest, null);
        }

        // Whether two decimal texts are the same number: the same sign, digits and place of the point.
        private static bool SameNumber(string a, string b) => Digits(a) == Digits(b);

        // The significant digits and the power of ten of the last one: 120 is ("12", 1), -0.05 is ("-5", -2), 0 is ("0", 0).
        internal static (string Digits, int Exponent) Digits(string text)
        {
            var negative = text.StartsWith('-');
            text = text.TrimStart('+', '-');
            var exponent = 0;
            var e = text.IndexOfAny(['e', 'E']);
            if (e >= 0)
            {
                exponent = int.Parse(text[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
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

        private static MySqlEditText ReadDateTime(MySqlEditColumn column, string text)
        {
            var match = DateTime.Match(text);
            if (!match.Success)
            {
                return new(null, "a date and time is written 2026-01-22 15:19:01, with up to six digits of a second after a point");
            }
            var fraction = Fraction(column, match.Groups[3].Value, out var problem);
            return problem is not null ? new(null, problem)
                : new(match.Groups[1].Value + " " + (match.Groups[2].Success ? match.Groups[2].Value : "00:00:00") + fraction, null);
        }

        private static MySqlEditText ReadTime(MySqlEditColumn column, string text)
        {
            var match = Time.Match(text);
            if (!match.Success)
            {
                return new(null, "a time is written 15:19:01, from -838:59:59 to 838:59:59, with up to six digits of a second after a point");
            }
            var fraction = Fraction(column, match.Groups[5].Value, out var problem);
            if (problem is not null)
            {
                return new(null, problem);
            }
            var hours = match.Groups[2].Value.TrimStart('0').PadLeft(2, '0');
            var time = $"{hours}:{match.Groups[3].Value}:{match.Groups[4].Value}{fraction}";
            return new((match.Groups[1].Length > 0 && time.Any(c => c is >= '1' and <= '9') ? "-" : "") + time, null);
        }

        // ".785" or "", without the zeros at the end; digits that the column doesn't keep must be zeros, or the server would round
        // them (MySQL) or cut them (MariaDB).
        private static string Fraction(MySqlEditColumn column, string digits, out string? problem)
        {
            problem = null;
            if (digits.Length > column.Precision && digits[column.Precision..].Any(c => c != '0'))
            {
                problem = column.Precision == 0
                    ? $"{column.TypeName} keeps whole seconds, and the value has a fraction of a second"
                    : string.Create(CultureInfo.InvariantCulture, $"{column.TypeName}({column.Precision}) keeps {column.Precision} digits of a second, and the value has more");
                return "";
            }
            var kept = digits.TrimEnd('0');
            return kept.Length == 0 ? "" : "." + kept;
        }

        // Members in the order of the definition, each once, as the server keeps them.
        private static MySqlEditText ReadSet(MySqlEditColumn column, string text)
        {
            if (text.Length == 0)
            {
                return new("", null);
            }
            var given = text.Split(',');
            if (given.Any(member => !column.Members.Contains(member, StringComparer.Ordinal)))
            {
                return new(null, "it has a value the column doesn't take: each must be one of the column's values, written exactly as defined, with commas between them");
            }
            return new(string.Join(",", column.Members.Where(member => given.Contains(member, StringComparer.Ordinal))), null);
        }

        // The server refuses a text that is too long, except when all that doesn't fit is white space: it cuts that off and says so only
        // in a note. And a char keeps no blanks at its end.
        private static MySqlEditText ReadText(MySqlEditColumn column, string text)
        {
            var isChar = column.TypeName.Equals("char", StringComparison.OrdinalIgnoreCase);
            if (isChar && text.EndsWith(' '))
            {
                return new(null, "char keeps no blanks at the end of a value");
            }
            if (text.Length == 0 || !char.IsWhiteSpace(text[^1]))
            {
                return new(text, null);
            }
            var characters = text.EnumerateRunes().LongCount();
            var length = isChar || column.TypeName.Equals("varchar", StringComparison.OrdinalIgnoreCase) ? characters : Bytes(column.CharacterSet, text, characters);
            return length > column.MaxLength
                ? new(null, $"{column.TypeName} would cut the white space at its end, because the value is too long")
                : new(text, null);
        }

        // The text types count bytes in their character set. For the East Asian ones the most a character can take, so never less than
        // the server counts: at worst a tinytext refuses white space that would have fitted.
        private static long Bytes(string? characterSet, string text, long characters)
        {
            var ascii = text.LongCount(char.IsAscii);
            return characterSet switch
            {
                null or "utf8mb4" or "utf8mb3" or "utf8" => Encoding.UTF8.GetByteCount(text),
                "utf16" or "utf16le" or "ucs2" => 2L * text.Length,
                "utf32" => 4 * characters,
                "big5" or "gbk" or "gb2312" or "sjis" or "cp932" or "euckr" => ascii + 2 * (characters - ascii),
                "ujis" or "eucjpms" => ascii + 3 * (characters - ascii),
                "gb18030" => ascii + 4 * (characters - ascii),
                _ => characters
            };
        }

        // MySQL keeps a JSON number as a bigint or a double, and of two members with one name only the last: digits and members would be
        // lost without an error. Text that isn't JSON is left to the server, which says where it goes wrong. (MariaDB's json is a text.)
        private static MySqlEditText ReadJson(string text)
        {
            var names = new Stack<HashSet<string>>();
            try
            {
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { MaxDepth = 1000 });
                while (reader.Read())
                {
                    switch (reader.TokenType)
                    {
                        case JsonTokenType.StartObject:
                            names.Push(new HashSet<string>(StringComparer.Ordinal));
                            break;
                        case JsonTokenType.EndObject:
                            names.Pop();
                            break;
                        case JsonTokenType.PropertyName when !names.Peek().Add(reader.GetString()!):
                            return new(null, "an object in it has two members with the same name, and MySQL keeps only one");
                        case JsonTokenType.Number when !KeepsNumber(Encoding.UTF8.GetString(reader.ValueSpan)):
                            return new(null, "a number in it has more digits than MySQL's JSON keeps (a whole number of 64 bits, or a double)");
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // InvalidOperationException: an escaped half of a character in a name.
            }
            return new(text, null);
        }

        // What MySQL keeps as a whole number of 64 bits; any other number is a double.
        private static bool IsWhole(string number)
            => long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
                || ulong.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out _);

        private static bool KeepsNumber(string number)
            => IsWhole(number)
                || (Real.IsMatch(number)
                    && double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture) is var value && double.IsFinite(value)
                    && SameNumber(number, value.ToString("R", CultureInfo.InvariantCulture)));

        // Whether MySQL would leave the loaded json as it is and report no error, although the typed one is written differently. An
        // UPDATE that changes nothing in the row isn't carried out, and MySQL compares a json by its meaning: 1 and 1.0 are equal,
        // and so are 0.0 and -0.0. (Members in another order are equal too, but MySQL shows them in its own order anyway.)
        internal static bool IsSkippedJson(string loaded, string typed)
        {
            try
            {
                var options = new JsonDocumentOptions { MaxDepth = 1000 };
                using var before = JsonDocument.Parse(loaded, options);
                using var after = JsonDocument.Parse(typed, options);
                return JsonElement.DeepEquals(before.RootElement, after.RootElement) && HasOtherNumbers(before.RootElement, after.RootElement);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return false;
            }
        }

        // a and b are equal. MySQL shows a whole number and a double differently (1, 1.0), and a double's -0.0.
        private static bool HasOtherNumbers(JsonElement a, JsonElement b) => a.ValueKind switch
        {
            JsonValueKind.Object => a.EnumerateObject().Any(member => HasOtherNumbers(member.Value, b.GetProperty(member.Name))),
            JsonValueKind.Array => a.EnumerateArray().Zip(b.EnumerateArray()).Any(pair => HasOtherNumbers(pair.First, pair.Second)),
            JsonValueKind.Number => IsWhole(a.GetRawText()) != IsWhole(b.GetRawText())
                || (!IsWhole(a.GetRawText()) && a.GetRawText().StartsWith('-') != b.GetRawText().StartsWith('-')),
            _ => false
        };

        // The JSON of a lone surrogate reaches .NET as that half; UTF-8 would turn it into another character.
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

        // ---- Writing ----

        // The kinds whose values the user writes freely: they go as parameters (Apply) or as MySqlSqlLiteral (the script). The
        // others are made only of the characters Read lets through (digits, signs, point, colon, blank, E, hex), and are written
        // into the SQL as they are, in Apply and in the script alike: a number as a number, because MySQL compares a text with a
        // number column as a double, and the driver has no type for a decimal of 65 digits.
        internal static bool IsFreeText(MySqlEditKind kind)
            => kind is MySqlEditKind.Text or MySqlEditKind.Enum or MySqlEditKind.Set or MySqlEditKind.Json or MySqlEditKind.Typed;

        // canonical: from Read.
        internal static string Inline(MySqlEditColumn column, string canonical) => column.Kind switch
        {
            // The float itself, as a double: the server keeps it as it is. As the shortest text it could become the float next to it.
            MySqlEditKind.Float => DoubleLiteral(float.Parse(canonical, NumberStyles.Float, CultureInfo.InvariantCulture)),
            MySqlEditKind.Double => DoubleLiteral(double.Parse(canonical, NumberStyles.Float, CultureInfo.InvariantCulture)),
            MySqlEditKind.Date or MySqlEditKind.DateTime or MySqlEditKind.Timestamp or MySqlEditKind.Time => "'" + canonical + "'",
            MySqlEditKind.Binary => "X'" + canonical[2..] + "'",
            _ => canonical
        };

        // With an E, so that MySQL reads a double, not a decimal.
        private static string DoubleLiteral(double value)
        {
            var text = value.ToString("R", CultureInfo.InvariantCulture);
            return text.Contains('E') ? text : text + "E0";
        }

        // ---- Comparing ----

        // The condition that the column holds exactly the value it was loaded with. value: its SQL (parameter, literal or Inline);
        // canonical: its text from Read. A key also gets the plain comparison, for the index.
        // - A text is compared byte by byte in the column's character set: the collation calls 'a' and 'A', 'a' and 'a ', or 'e'
        //   and 'é' equal. Converted to the column's character set, a value the server reads with a lost character doesn't equal
        //   the stored one, so the row is reported as changed instead of another one being found.
        // - MySQL's json by its text, which is the one the server sends for it.
        // - A date that the calendar doesn't have (0000-00-00, 2026-00-15, or 2026-02-31 stored with ALLOW_INVALID_DATES) by its
        //   text: in an UPDATE in strict mode, comparing it as a date is error 1292.
        // - A double(M,D) by the text the server sends for it, read back as a double: the server rounds it in its own way (1.61 is
        //   stored as 1.6099999999999999 and sent as 1.61), so = finds nothing. CAST AS CHAR writes that same text; a CAST to a
        //   decimal rounds the shortest text instead, which near 16 digits is another number, and a row changed meanwhile would pass.
        //   As a key too, without the plain comparison: the statement reads the whole table.
        // - Everything else by its type: a number with a number, a uuid with a uuid.
        internal static string Equal(MySqlEditColumn column, string value, string canonical, bool key) => column.Kind switch
        {
            MySqlEditKind.Text or MySqlEditKind.Enum or MySqlEditKind.Set
                => (key ? $"{column.Quoted} = {value} AND " : "") + $"CAST({column.Quoted} AS BINARY) = CAST(CONVERT({value} USING {column.CharacterSet}) AS BINARY)",
            MySqlEditKind.Json
                => $"CAST(CAST({column.Quoted} AS CHAR CHARACTER SET utf8mb4) AS BINARY) = CAST(CONVERT({value} USING utf8mb4) AS BINARY)",
            MySqlEditKind.Date or MySqlEditKind.DateTime or MySqlEditKind.Timestamp when !IsCalendarDate(canonical)
                => $"CAST({column.Quoted} AS CHAR) = '{Padded(column, canonical)}'",
            MySqlEditKind.Double when column.FixedDecimals is not null => $"CAST({column.Quoted} AS CHAR) + 0E0 = {value}",
            _ => $"{column.Quoted} = {value}"
        };

        // The date part of a date, datetime or timestamp text. Year 0 isn't in .NET's calendar either.
        private static bool IsCalendarDate(string canonical)
            => DateOnly.TryParseExact(canonical[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        // As CAST(… AS CHAR) writes it: with all the column's digits of a second.
        private static string Padded(MySqlEditColumn column, string canonical)
        {
            if (column.Kind == MySqlEditKind.Date || column.Precision == 0)
            {
                return canonical;
            }
            var point = canonical.IndexOf('.');
            var fraction = point < 0 ? "" : canonical[(point + 1)..];
            return (point < 0 ? canonical : canonical[..point]) + "." + fraction.PadRight(column.Precision, '0');
        }
    }
}

using MongoDB.Bson;
using System.Globalization;

namespace MDBNavigator.Providers.MongoDb
{
    // JavaScript's numbers as the BSON types mongosh gives them: a whole number that fits into 32 bits is an int (1.0 and 1e3 too, for
    // JavaScript doesn't tell them from 1 and 1000), everything else a double.
    // One difference, on purpose: a whole number that a double can't hold exactly (9007199254740993) becomes a long, and one that is too
    // large for that an error. mongosh changes such a number without a word, and a delete could then hit another document.
    internal static class MongoNumbers
    {
        internal const string NotANumber = "This isn't a number. A text needs quotes around it.";
        internal const string LeadingZero = "A number can't begin with 0. For an octal number write 0o in front of it.";
        internal const string TooLarge = "This number is too large. NumberDecimal(\"…\") holds up to 34 digits.";

        // text: the token, without a sign in front of it.
        internal static BsonValue Read(ReadOnlySpan<char> text, bool isNegative, int offset)
        {
            MongoScriptException Error(string message) => new(message, offset);

            if (text.Length > 1 && text[0] == '0' && RadixOf(text[1]) is var radix and not 0)
            {
                return AreDigits(text[2..], radix) ? Whole(Digits(text[2..], radix), isNegative) ?? throw Error(TooLarge) : throw Error(NotANumber);
            }
            // 5n, a BigInt: always a long.
            if (text[^1] == 'n' && AreDigits(text[..^1], 10))
            {
                return Digits(text[..^1], 10) is { } big && FitsLong(AsSigned(big, isNegative))
                    ? new BsonInt64((long)AsSigned(big, isNegative))
                    : throw Error(TooLarge);
            }
            if (!IsDecimal(text, out var isWhole))
            {
                throw Error(NotANumber);
            }
            if (text.Length > 1 && text[0] == '0' && (char.IsAsciiDigit(text[1]) || text[1] == '_'))
            {
                throw Error(LeadingZero);
            }
            if (isWhole)
            {
                return Whole(Digits(text, 10), isNegative) ?? throw Error(TooLarge);
            }

            var number = double.Parse(text.ToString().Replace("_", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture);
            return double.IsFinite(number) ? FromDouble(isNegative ? -number : number) : throw Error(TooLarge);
        }

        // As mongosh does with a number of its own.
        internal static BsonValue FromDouble(double number)
            => number >= int.MinValue && number <= int.MaxValue && Math.Truncate(number) == number && !(number == 0 && double.IsNegative(number))
                ? new BsonInt32((int)number)
                : new BsonDouble(number);

        // The number as a long, when it is a whole one that fits.
        internal static long? AsLong(BsonValue value) => value switch
        {
            BsonInt32 number => number.Value,
            BsonInt64 number => number.Value,
            // 2^63 itself doesn't fit.
            BsonDouble number when Math.Truncate(number.Value) == number.Value && number.Value >= long.MinValue && number.Value < -(double)long.MinValue
                => (long)number.Value,
            _ => null
        };

        // Null when it fits neither a double exactly nor a long.
        private static BsonValue? Whole(Int128? digits, bool isNegative)
        {
            if (digits is not { } magnitude)
            {
                return null;
            }
            if (magnitude == 0 && isNegative)
            {
                return new BsonDouble(-0.0);
            }
            var number = AsSigned(magnitude, isNegative);
            return number >= int.MinValue && number <= int.MaxValue ? new BsonInt32((int)number)
                : (Int128)(double)number == number ? new BsonDouble((double)number)
                : FitsLong(number) ? new BsonInt64((long)number)
                : null;
        }

        private static Int128 AsSigned(Int128 magnitude, bool isNegative) => isNegative ? -magnitude : magnitude;

        private static bool FitsLong(Int128 number) => number >= long.MinValue && number <= long.MaxValue;

        private static int RadixOf(char c) => c switch
        {
            'x' or 'X' => 16,
            'o' or 'O' => 8,
            'b' or 'B' => 2,
            _ => 0
        };

        // 0 to 15; 16 for every other character.
        private static int Digit(char c) => char.IsAsciiHexDigit(c) ? char.IsAsciiDigit(c) ? c - '0' : (c | 0x20) - 'a' + 10 : 16;

        // One or more, with _ only between two of them.
        private static bool AreDigits(ReadOnlySpan<char> text, int radix)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '_' ? i == 0 || i == text.Length - 1 || text[i - 1] == '_' : Digit(text[i]) >= radix)
                {
                    return false;
                }
            }
            return text.Length > 0;
        }

        // Null for a number of more than 100 bits.
        private static Int128? Digits(ReadOnlySpan<char> digits, int radix)
        {
            Int128 number = 0;
            foreach (var c in digits)
            {
                if (c == '_')
                {
                    continue;
                }
                number = number * radix + Digit(c);
                if (number > Int128.One << 100)
                {
                    return null;
                }
            }
            return number;
        }

        // 12, 1.5, .5, 5., 1e3, 1.5e-3.
        private static bool IsDecimal(ReadOnlySpan<char> text, out bool isWhole)
        {
            var exponent = text.IndexOfAny('e', 'E');
            var number = exponent < 0 ? text : text[..exponent];
            var dot = number.IndexOf('.');
            isWhole = exponent < 0 && dot < 0;
            if (exponent >= 0)
            {
                var power = text[(exponent + 1)..];
                if (!AreDigits(power.Length > 0 && power[0] is '+' or '-' ? power[1..] : power, 10))
                {
                    return false;
                }
            }
            if (dot < 0)
            {
                return AreDigits(number, 10);
            }
            // The lexer takes a single . for a mark, so one of the two sides has digits.
            return (dot == 0 || AreDigits(number[..dot], 10)) && (dot == number.Length - 1 || AreDigits(number[(dot + 1)..], 10));
        }
    }
}

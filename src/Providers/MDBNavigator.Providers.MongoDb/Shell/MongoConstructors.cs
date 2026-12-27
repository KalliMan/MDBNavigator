using MongoDB.Bson;
using System.Globalization;

namespace MDBNavigator.Providers.MongoDb
{
    // ObjectId("…"), ISODate("…") and the others: the types of BSON that JavaScript has no literal for. Both the old names of the mongo
    // shell (NumberLong) and those mongosh prints its results with (Long).
    // Stricter than mongosh, which reads NumberLong("abc") as 0 and a broken base64 text as nothing: a value that isn't what it says is an
    // error here.
    internal static class MongoConstructors
    {
        internal const string DateWithoutNew = "Date() gives a text in JavaScript, not a date. Write new Date(…) or ISODate(…).";
        internal const string LocalDate = "new Date takes one text or the milliseconds since 1970 here, such as new Date(\"2026-01-31\").";

        // Usage: an example that is right. Min, Max: how many arguments. Read: null for arguments that don't fit.
        private sealed record Constructor(string Usage, int Min, int Max, Func<IReadOnlyList<BsonValue>, BsonValue?> Read);

        private static readonly Constructor Long = new("NumberLong(\"5\")", 1, 1, a => LongOf(a[0]) is { } number ? new BsonInt64(number) : null);
        private static readonly Constructor Int = new("NumberInt(5)", 1, 1, a => LongOf(a[0]) is >= int.MinValue and <= int.MaxValue and var number ? new BsonInt32((int)number) : null);
        private static readonly Constructor DecimalNumber = new("NumberDecimal(\"1.50\")", 1, 1, a => Decimal(TextOrNumber(a[0])));

        private static readonly Dictionary<string, Constructor> All = new(StringComparer.Ordinal)
        {
            ["ObjectId"] = new("ObjectId(\"64a1b2c3d4e5f60718293a4b\")", 0, 1,
                a => a.Count == 0 ? ObjectId.GenerateNewId() : Text(a[0]) is { } text && IsObjectId(text) ? ObjectId.Parse(text) : null),
            ["ISODate"] = new("ISODate(\"2026-01-31T18:30:00Z\")", 0, 1, a => a.Count == 0 ? Now() : Text(a[0]) is { } text ? MongoDates.Read(text) : null),
            ["Date"] = new("new Date(\"2026-01-31\")", 0, 1,
                a => a.Count == 0 ? Now() : Text(a[0]) is { } text ? MongoDates.Read(text) : MongoNumbers.AsLong(a[0]) is { } milliseconds ? new BsonDateTime(milliseconds) : null),
            ["NumberLong"] = Long,
            ["Long"] = Long,
            ["NumberInt"] = Int,
            ["Int32"] = Int,
            ["NumberDecimal"] = DecimalNumber,
            ["Decimal128"] = DecimalNumber,
            // The only way to a double that is a whole number: 1.0 is an int, as in mongosh.
            ["Double"] = new("Double(1.5)", 1, 1, a => Double(TextOrNumber(a[0]))),
            ["UUID"] = new("UUID(\"00112233-4455-6677-8899-aabbccddeeff\")", 0, 1, a => a.Count == 0 ? Uuid(Guid.NewGuid().ToString()) : Uuid(Text(a[0]))),
            ["BinData"] = new("BinData(0, \"AQID\")", 2, 2, a => MongoNumbers.AsLong(a[0]) is >= 0 and <= 255 and var type && Text(a[1]) is { } bytes ? Binary((int)type, bytes) : null),
            // The second form is how mongosh prints it.
            ["Timestamp"] = new("Timestamp(1767225600, 1)", 1, 2, a => a.Count == 2 ? Timestamp(a[0], a[1])
                : a[0] is BsonDocument { ElementCount: 2 } both && both.Contains("t") && both.Contains("i") ? Timestamp(both["t"], both["i"]) : null),
            ["RegExp"] = new("new RegExp(\"^a\", \"i\")", 1, 2, a => Text(a[0]) is not null && (a.Count == 1 || Text(a[1]) is not null) ? BsonNull.Value : null),
            ["MinKey"] = new("MinKey()", 0, 0, _ => BsonMinKey.Value),
            ["MaxKey"] = new("MaxKey()", 0, 0, _ => BsonMaxKey.Value)
        };

        internal static IEnumerable<string> Names => All.Keys;

        // For the assistant. Two names of one type are one there.
        internal static IEnumerable<string> Usages => All.Values.Select(constructor => constructor.Usage).Distinct();

        internal static bool IsKnown(string name) => All.ContainsKey(name);

        internal static string UsageOf(string name) => All[name].Usage;

        // Throws for a call of something that isn't a type.
        internal static void Check(string name, int offset)
        {
            if (name == "Code")
            {
                throw new MongoScriptException(name + MongoValueReader.ServerSideJavaScript, offset, isRefusal: true);
            }
            if (!IsKnown(name))
            {
                throw new MongoScriptException($"There is no {MongoWords.Quoted(name)} for a value.{MongoWords.DidYouMean(name, Names)}", offset);
            }
        }

        // offset: the name's.
        internal static BsonValue Read(string name, int offset, bool isNew, IReadOnlyList<MongoArgument> arguments)
        {
            Check(name, offset);
            var constructor = All[name];
            if (name == "Date" && !isNew)
            {
                throw new MongoScriptException(DateWithoutNew, offset);
            }
            if (name == "Date" && arguments.Count > 1)
            {
                throw new MongoScriptException(LocalDate, arguments[1].Offset);
            }
            if (arguments.Count < constructor.Min || arguments.Count > constructor.Max)
            {
                throw new MongoScriptException($"{name} is written {constructor.Usage}.", arguments.Count > constructor.Max ? arguments[constructor.Max].Offset : offset);
            }
            var value = constructor.Read([.. arguments.Select(argument => argument.Value)])
                ?? throw new MongoScriptException(name is "Date" or "ISODate" && arguments[0].Value.IsString ? MongoDates.BadDate
                    : $"This isn't a value for {name}, which is written {constructor.Usage}.", arguments[0].Offset);
            // Not in the table: its two texts have places of their own to complain about.
            return name == "RegExp"
                ? MongoTexts.Regex(arguments[0].Value.AsString, arguments.Count == 2 ? arguments[1].Value.AsString : "", arguments[0].Offset, arguments[^1].Offset)
                : value;
        }

        private static string? Text(BsonValue value) => (value as BsonString)?.Value;

        private static BsonDateTime Now() => new(DateTime.UtcNow);

        private static long? LongOf(BsonValue value) => value.IsString ? WholeNumber(value.AsString) : MongoNumbers.AsLong(value);

        // A number as JavaScript writes it, for a type that is made from text.
        private static string? TextOrNumber(BsonValue value) => value switch
        {
            BsonString text => text.Value,
            BsonDouble number => number.Value.ToString("R", CultureInfo.InvariantCulture),
            BsonInt32 or BsonInt64 => value.ToString(),
            _ => null
        };

        internal static bool IsObjectId(string text) => text.Length == 24 && text.All(char.IsAsciiHexDigit);

        internal static long? WholeNumber(string? text)
            => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

        internal static BsonDouble? Double(string? text) => text switch
        {
            "Infinity" => new BsonDouble(double.PositiveInfinity),
            "-Infinity" => new BsonDouble(double.NegativeInfinity),
            "NaN" => new BsonDouble(double.NaN),
            _ => double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number)
                && double.IsFinite(number) ? new BsonDouble(number) : null
        };

        internal static BsonDecimal128? Decimal(string? text) => Decimal128.TryParse(text, out var number) ? new BsonDecimal128(number) : null;

        internal static BsonBinaryData? Uuid(string? text)
            => Guid.TryParseExact(text, "D", out var uuid) || Guid.TryParseExact(text, "N", out uuid) ? new BsonBinaryData(uuid, GuidRepresentation.Standard) : null;

        // Null for a text that isn't base64, and for a UUID of another length than 16 bytes.
        internal static BsonBinaryData? Binary(int subType, string base64)
        {
            // Convert would skip white space.
            var bytes = new byte[base64.Length / 4 * 3];
            if (base64.Any(char.IsWhiteSpace) || !Convert.TryFromBase64String(base64, bytes, out var length))
            {
                return null;
            }
            var type = (BsonBinarySubType)subType;
            return type is BsonBinarySubType.UuidLegacy or BsonBinarySubType.UuidStandard && length != 16 ? null : new BsonBinaryData(bytes[..length], type);
        }

        // Two unsigned numbers of 32 bits.
        internal static BsonTimestamp? Timestamp(BsonValue seconds, BsonValue increment)
            => MongoNumbers.AsLong(seconds) is >= 0 and <= uint.MaxValue and var t && MongoNumbers.AsLong(increment) is >= 0 and <= uint.MaxValue and var i
                ? new BsonTimestamp((long)((ulong)t << 32 | (uint)i))
                : null;
    }
}

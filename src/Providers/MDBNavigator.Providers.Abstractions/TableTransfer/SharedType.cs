namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // One of these types with its limits. Made only by the members below, so a limit that a kind doesn't have can't be set.
    public sealed record SharedType
    {
        // SQL Server has the most: 100 nanoseconds.
        public const int MaxFractionDigits = 7;

        private SharedType(SharedTypeKind kind)
        {
            Kind = kind;
        }

        public SharedTypeKind Kind { get; }

        // Text: the most characters (Unicode code points); Binary: the most bytes. Null: no limit. 0 is possible (MySQL has varchar(0)).
        public int? MaxLength { get; private init; }

        // Decimal: all digits, and those after the point. Both null: the source sets no limit (PostgreSQL's plain numeric).
        public int? Precision { get; private init; }
        public int? Scale { get; private init; }

        // Time, DateTime, Instant: the digits of a second, 0 to 7. Never null for these.
        public int? FractionDigits { get; private init; }

        public static SharedType Boolean { get; } = new(SharedTypeKind.Boolean);
        public static SharedType Int16 { get; } = new(SharedTypeKind.Int16);
        public static SharedType Int32 { get; } = new(SharedTypeKind.Int32);
        public static SharedType Int64 { get; } = new(SharedTypeKind.Int64);
        public static SharedType Float32 { get; } = new(SharedTypeKind.Float32);
        public static SharedType Float64 { get; } = new(SharedTypeKind.Float64);
        public static SharedType Date { get; } = new(SharedTypeKind.Date);
        public static SharedType Uuid { get; } = new(SharedTypeKind.Uuid);
        public static SharedType Json { get; } = new(SharedTypeKind.Json);

        public static SharedType Decimal() => new(SharedTypeKind.Decimal);

        // 1 <= precision, 0 <= scale <= precision. No upper limit: PostgreSQL has 1000 digits, and the target says what it can hold.
        public static SharedType Decimal(int precision, int scale)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(precision, 1);
            ArgumentOutOfRangeException.ThrowIfNegative(scale);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(scale, precision);
            return new(SharedTypeKind.Decimal) { Precision = precision, Scale = scale };
        }

        public static SharedType Text(int? maxLength = null) => WithLength(SharedTypeKind.Text, maxLength);

        public static SharedType Binary(int? maxLength = null) => WithLength(SharedTypeKind.Binary, maxLength);

        public static SharedType Time(int fractionDigits) => WithFraction(SharedTypeKind.Time, fractionDigits);

        public static SharedType DateTime(int fractionDigits) => WithFraction(SharedTypeKind.DateTime, fractionDigits);

        public static SharedType Instant(int fractionDigits) => WithFraction(SharedTypeKind.Instant, fractionDigits);

        // For test names and messages of failed tests: "Decimal(10,2)", "Text(20)", "Text", "Time(6)", "Uuid".
        public override string ToString()
            => Precision is { } precision ? $"{Kind}({precision},{Scale})"
                : (MaxLength ?? FractionDigits) is { } limit ? $"{Kind}({limit})"
                : Kind.ToString();

        private static SharedType WithLength(SharedTypeKind kind, int? maxLength)
        {
            if (maxLength is { } length)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(length, nameof(maxLength));
            }
            return new(kind) { MaxLength = maxLength };
        }

        private static SharedType WithFraction(SharedTypeKind kind, int fractionDigits)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(fractionDigits);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(fractionDigits, MaxFractionDigits);
            return new(kind) { FractionDigits = fractionDigits };
        }
    }
}

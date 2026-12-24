using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.PostgreSQL
{
    // One column of a table on its way to another database type, as PostgresTransferReader's catalog query gives it.
    internal sealed class PostgresTransferColumnRow
    {
        public string Name { get; set; } = string.Empty;
        // format_type of the column's own type, and of the type under it when that is a domain (else the same).
        public string DataType { get; set; } = string.Empty;
        public string BaseDataType { get; set; } = string.Empty;
        // The type under all domains: its oid, its modifier (-1: none) and pg_type.typtype.
        public long TypeId { get; set; }
        public int TypeModifier { get; set; }
        public string TypeKind { get; set; } = string.Empty;
        public bool IsDomain { get; set; }
        public bool HasDomainChecks { get; set; }
        // The column's own NOT NULL, or that of one of its domains.
        public bool NotNull { get; set; }
        public bool IsIdentity { get; set; }
        // pg_get_expr of the default; null for none, and for a generated column.
        public string? DefaultExpression { get; set; }
        // The step of the identity's sequence, or of the one that the default uses; null without one.
        public long? Increment { get; set; }
        public bool CanRead { get; set; }
        public int? KeyPosition { get; set; }
    }

    // What PostgreSQL's columns are in shared types (docs/specs/copy-across-types.md, "What each source type becomes"). Pure, so
    // it is tested without a database.
    internal static partial class PostgresTransferColumns
    {
        // Built-in types by oid: these never change, and a type of the user's own can have any name. A type that isn't here
        // travels as text.
        private const long Bool = 16, Bytea = 17, Name = 19, Int8 = 20, Int2 = 21, Int4 = 23, Text = 25, Json = 114, Float4 = 700, Float8 = 701,
            Date = 1082, Time = 1083, Timestamp = 1114, TimestampTz = 1184, Numeric = 1700, Uuid = 2950, Jsonb = 3802, Varchar = 1043;

        // char(n), whose values are filled up with blanks.
        internal const long Bpchar = 1042;

        // The longest name and the longest enum label, in bytes, so also in characters.
        private const int MaxNameLength = 63;

        internal static SharedColumn Column(PostgresTransferColumnRow row)
        {
            var type = TypeOf(row.TypeId, row.TypeModifier);
            var isNumbered = type?.Kind is SharedTypeKind.Int16 or SharedTypeKind.Int32 or SharedTypeKind.Int64
                && (row.IsIdentity || (row.DefaultExpression is { } expression && NextValue().IsMatch(expression)));
            var remarks = new List<TransferRemark>();
            if (row.TypeId == Bpchar)
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Fact, "The blanks that fill up a char are left out."));
            }
            if (row.HasDomainChecks)
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Loss, "The checks of its domain aren't copied."));
            }
            if (isNumbered && row.Increment is { } step and not 1)
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Loss, FormattableString.Invariant($"The source numbers this column in steps of {step}, which isn't copied.")));
            }
            return new SharedColumn
            {
                Name = row.Name,
                // An enum's labels are names, and with a length its column can be a key on every server.
                Type = type ?? SharedType.Text(row.TypeKind == "e" ? MaxNameLength : null),
                SourceType = SourceTypeOf(row),
                IsNullable = !row.NotNull,
                KeyPosition = row.KeyPosition,
                IsNumbered = isNumbered,
                IsAsText = type is null,
                StopsIf = StopsIf(type),
                Remarks = remarks
            };
        }

        internal static LeftOutColumn LeftOut(PostgresTransferColumnRow row)
            => new(row.Name, SourceTypeOf(row), "you aren't allowed to read it", row.KeyPosition is not null);

        // A domain's name says nothing of what is in it.
        private static string SourceTypeOf(PostgresTransferColumnRow row) => row.IsDomain ? $"{row.DataType} ({row.BaseDataType})" : row.DataType;

        // PostgreSQL's values that the shared type can't say (SharedValue.Read refuses them). A numeric with limits takes no Infinity.
        private static string? StopsIf(SharedType? type) => type?.Kind switch
        {
            SharedTypeKind.Decimal => type.Precision is null ? "a number is NaN or Infinity" : "a number is NaN",
            SharedTypeKind.Date or SharedTypeKind.DateTime or SharedTypeKind.Instant => "a date is infinity or not in the years 0001 to 9999",
            SharedTypeKind.Time => "a time is 24:00:00",
            _ => null
        };

        // Null: no shared type fits. modifier: pg_attribute.atttypmod, or the domain's; -1 for none.
        private static SharedType? TypeOf(long type, int modifier) => type switch
        {
            Bool => SharedType.Boolean,
            Int2 => SharedType.Int16,
            Int4 => SharedType.Int32,
            Int8 => SharedType.Int64,
            Numeric => Decimal(modifier),
            Float4 => SharedType.Float32,
            Float8 => SharedType.Float64,
            // The modifier has the 4 bytes of the value's header in it.
            Varchar or Bpchar => SharedType.Text(modifier < 0 ? null : modifier - 4),
            Text => SharedType.Text(),
            Name => SharedType.Text(MaxNameLength),
            Bytea => SharedType.Binary(),
            Date => SharedType.Date,
            Time => SharedType.Time(FractionDigits(modifier)),
            Timestamp => SharedType.DateTime(FractionDigits(modifier)),
            TimestampTz => SharedType.Instant(FractionDigits(modifier)),
            Uuid => SharedType.Uuid,
            Json or Jsonb => SharedType.Json,
            _ => null
        };

        // Without a precision PostgreSQL keeps microseconds.
        private static int FractionDigits(int modifier) => modifier < 0 ? 6 : modifier;

        private static SharedType Decimal(int modifier)
        {
            if (modifier < 0)
            {
                return SharedType.Decimal();
            }
            var precision = ((modifier - 4) >> 16) & 0xFFFF;
            // 11 bits with a sign, since PostgreSQL 15. Before, a scale was 0 to 1000, which reads the same.
            var scale = (((modifier - 4) & 0x7FF) ^ 1024) - 1024;
            // The smallest shared type that holds the same numbers: numeric(5,-2) has up to 7 digits, the last two always 0, and
            // numeric(3,5) has up to 5 places, the first two always 0.
            return scale < 0 ? SharedType.Decimal(precision - scale, 0) : SharedType.Decimal(Math.Max(precision, scale), scale);
        }

        // The default of a serial column, and of one that was given a sequence by hand: exactly the next number of a sequence.
        // "nextval(...) * 2" is an ordinary default.
        [GeneratedRegex(@"^nextval\('(?:[^']|'')+'::regclass\)\z", RegexOptions.CultureInvariant)]
        private static partial Regex NextValue();
    }
}

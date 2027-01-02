using MDBNavigator.Providers.Abstractions.TableTransfer;
using Oracle.ManagedDataAccess.Client;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // A column on its way from another database type into a column of Oracle, new or existing. Pure, so it has unit tests.
    // Oracle refuses most values that don't fit, and some it changes without a word: it rounds decimals and fractions of a second, makes the 15th of the ten days
    // that its calendar leaves out, and NULL of an empty text (OracleEditValue has the list). So every value is checked here before it is sent.
    internal sealed class OracleTransferColumn
    {
        private readonly SharedTypeKind _from;
        private readonly SharedType? _writtenAs;
        private readonly OracleSession _session;

        internal OracleTransferColumn(SharedColumn source, OracleCopyColumn target, OracleSession session)
        {
            Source = source;
            Target = target;
            _session = session;
            _from = source.Type.Kind;
            _writtenAs = _from == SharedTypeKind.Text ? OracleTransferSql.WrittenAs(target) : null;
        }

        internal SharedColumn Source { get; }
        internal OracleCopyColumn Target { get; }

        private OracleEditColumn Edit => Target.Edit;

        // ---- Reading ----

        // The value as OracleRowWriter takes it for Write, or why the target can't have it: a clause without the value and without a full stop, for
        // TransferValueException. Both null: NULL.
        internal (object? Value, string? Problem) Read(string? value)
        {
            if (value is null)
            {
                // Not left to the server, which would take the default instead (DEFAULT ON NULL).
                return (null, Target.IsNullable ? null : "the target's column takes no NULL");
            }
            if (value.Length == 0 && OracleTransferSql.EmptyIsNull(Target))
            {
                return (null, Target.IsNullable ? null : "it is empty, which is NULL to Oracle, and the target's column takes no NULL");
            }
            if (_writtenAs is not null && SharedValue.Read(_writtenAs, value).Text != value)
            {
                return No($"the text isn't written exactly as a value of the target's type {Edit.TypeText} is");
            }
            return Target.Form switch
            {
                OracleCopyForm.Number => ToNumber(value),
                OracleCopyForm.BinaryFloat => ToBinary(value, isFloat: true),
                OracleCopyForm.BinaryDouble => ToBinary(value, isFloat: false),
                OracleCopyForm.Boolean => ToBoolean(value),
                OracleCopyForm.Date or OracleCopyForm.Timestamp or OracleCopyForm.TimestampTz or OracleCopyForm.TimestampLtz => ToMoment(value),
                OracleCopyForm.Json => OracleTransferJson.Problem(value) is { } wrong ? No(wrong) : Edited(value),
                OracleCopyForm.Raw or OracleCopyForm.LargeBinary or OracleCopyForm.LongRaw => ToBytes(value),
                OracleCopyForm.Text => ToText(value),
                OracleCopyForm.LargeText or OracleCopyForm.Long => (value, null),
                _ => Edited(value)
            };
        }

        private static (object? Value, string? Problem) No(string problem) => (null, problem);

        // By Edit Data's rules, as an import does.
        private (object? Value, string? Problem) Edited(string value)
            => OracleEditValue.Read(Edit, value) is { Text: { } text } ? (OracleEditValue.Sent(Edit, text), null) : No(OracleEditValue.Read(Edit, value).Problem!);

        private (object? Value, string? Problem) ToNumber(string value)
        {
            if (_from == SharedTypeKind.Boolean)
            {
                return (value == "true" ? "1" : "0", null);
            }
            if (value is "NaN" or "Infinity" or "-Infinity")
            {
                return No($"{Edit.TypeText} has no NaN and no infinite number");
            }
            var (text, problem) = OracleEditValue.Read(Edit, value);
            return problem is not null ? No(problem) : OracleEditValue.TooManyDigits(Edit, text!) is { } tooMany ? No(tooMany) : (text, null);
        }

        // A number goes in when the column shows the same one: 0.1 does, although no floating-point number is a tenth. A float into a BINARY_DOUBLE is the double
        // with its value: its short text could be another one.
        private (object? Value, string? Problem) ToBinary(string value, bool isFloat)
        {
            if (_from == SharedTypeKind.Float32)
            {
                var number = float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
                return (isFloat ? (object)number : (double)number, null);
            }
            if (_from == SharedTypeKind.Float64 && !isFloat)
            {
                return (double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture), null);
            }
            var (text, problem) = OracleEditValue.Read(Edit, value);
            return problem is not null ? No(problem)
                : (isFloat ? (object)float.Parse(text!, NumberStyles.Float, CultureInfo.InvariantCulture) : double.Parse(text!, NumberStyles.Float, CultureInfo.InvariantCulture), null);
        }

        private static (object? Value, string? Problem) ToBoolean(string value) => value switch
        {
            "true" or "1" => (true, null),
            "false" or "0" or "-0" => (false, null),
            _ => No("a boolean takes only the numbers 0 and 1")
        };

        private (object? Value, string? Problem) ToMoment(string value)
        {
            if (_from == SharedTypeKind.Date)
            {
                return Edited(value + " 00:00:00");
            }
            if (Target.Form == OracleCopyForm.TimestampTz)
            {
                // The offset stays: 2026-01-22 15:19:01.5 +02:00.
                return Edited(value.Insert(value.Length - "+00:00".Length, " "));
            }
            // The moment as a time in UTC: a column without a time zone keeps no offset, and the review has said so. In the app, because Oracle's calendar is another
            // one before 1582.
            return Edited(_from == SharedTypeKind.Instant || Target.Form == OracleCopyForm.TimestampLtz
                ? SharedValue.FromDateTime(DateTimeOffset.ParseExact(value, "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture).UtcDateTime) : value);
        }

        private (object? Value, string? Problem) ToBytes(string value)
        {
            var count = value.Length / 2;
            return Target.Form == OracleCopyForm.Raw && count > OracleTransferSql.RawLength(Target)
                ? No(string.Create(CultureInfo.InvariantCulture, $"it has {count:N0} bytes, more than {Edit.TypeText} has room for"))
                : (Convert.FromHexString(value), null);
        }

        private (object? Value, string? Problem) ToText(string value)
        {
            if (Edit.IsFixedLength && value.EndsWith(' '))
            {
                return No($"{Target.DataType} keeps no blanks at the end of a text");
            }
            // Only an emoji and the like are two of .NET's characters. The national set counts as .NET does.
            var characters = Edit.IsNational ? value.Length : value.Length - value.Count(char.IsLowSurrogate);
            if (Edit.MaxCharacters is { } room && characters > room)
            {
                return No(string.Create(CultureInfo.InvariantCulture, $"it has {characters:N0} characters, more than {Edit.TypeText} has room for"));
            }
            // The bytes of another character set only the server can count.
            return !Edit.IsNational && _session.IsUnicode && Edit.MaxBytes is { } bytes && value.Length * 3L > bytes && Bytes(value) is var count && count > bytes
                ? No(string.Create(CultureInfo.InvariantCulture, $"it has {count:N0} bytes, and {Edit.TypeText} has room for {bytes:N0}"))
                : (value, null);
        }

        // UTF8 is Oracle's old one, where an emoji has six bytes.
        private int Bytes(string text) => Encoding.UTF8.GetByteCount(text) + (_session.Charset == "UTF8" ? 2 * text.Count(char.IsLowSurrogate) : 0);

        // ---- Writing ----

        internal OracleWrite Write => Target.Form switch
        {
            OracleCopyForm.Number or OracleCopyForm.Date or OracleCopyForm.Timestamp or OracleCopyForm.TimestampTz or OracleCopyForm.TimestampLtz or OracleCopyForm.DayInterval or OracleCopyForm.YearInterval
                => new(Target.Name, Target.Written, OracleDbType.Varchar2, OracleEditValue.Converted(Edit, ":p")),
            // Its text, which the server reads; not its own binary form, as between two servers of Oracle.
            OracleCopyForm.Json => new(Target.Name, Target.Written, OracleDbType.Long, IsLarge: true, InServerSet: !_session.IsUnicode, IsJson: true),
            _ => OracleTableCopySql.Write(Target.Form!.Value, Target.Name, Edit.IsNational, _session)
        };
    }
}

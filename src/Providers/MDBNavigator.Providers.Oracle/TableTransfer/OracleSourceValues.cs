using MDBNavigator.Providers.Abstractions.TableTransfer;
using Oracle.ManagedDataAccess.Client;
using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // A value of Oracle as its shared text, or why it has none. The text comes with the problem too, for the message that only the user sees.
    // room: the most characters that the value may have. A CLOB or BLOB with more isn't loaded: then both are null.
    internal static class OracleSourceValues
    {
        internal const string NotAsStored = "it has bytes that are no character of its character set, or it is hidden from this user";

        internal static (string? Text, string? Problem) Read(OracleDataReader reader, int i, OracleSourceColumn column, byte[]? hash, long room, OracleSession session)
        {
            switch (column.Form)
            {
                case OracleSourceForm.Number:
                    // All digits, without an exponent, and the same in every culture (tried).
                    return Number(column.Shared.Type, reader.GetOracleDecimal(i).ToString());
                case OracleSourceForm.BinaryFloat:
                    return (SharedValue.FromSingle(reader.GetFloat(i)), null);
                case OracleSourceForm.BinaryDouble:
                    return (SharedValue.FromDouble(reader.GetDouble(i)), null);
                case OracleSourceForm.Boolean:
                    return (SharedValue.FromBoolean(reader.GetBoolean(i)), null);
                case OracleSourceForm.Moment:
                    return Moment(column.Shared.Type, reader.GetString(i));
                case OracleSourceForm.Plain:
                    return (reader.GetString(i), null);
                case OracleSourceForm.Text or OracleSourceForm.FixedText:
                    var text = reader.GetOracleString(i).Value;
                    return !OracleTableCopySql.IsAsStored(text, hash, column.Source.Edit.IsNational, session) ? (text, NotAsStored)
                        : Text(column.Form == OracleSourceForm.FixedText ? text.TrimEnd(' ') : text);
                case OracleSourceForm.Long:
                    return Text(reader.GetOracleString(i).Value);
                case OracleSourceForm.LargeText:
                    using (var clob = reader.GetOracleClob(i))
                    {
                        // Its length is in bytes of UTF-16.
                        if (clob.Length / 2 > room)
                        {
                            return (null, null);
                        }
                        var large = clob.Length == 0 ? "" : clob.Value;
                        return column.Shared.Type.Kind == SharedTypeKind.Json ? Shared(column.Shared.Type, large) : Text(large);
                    }
                case OracleSourceForm.LargeBytes:
                    using (var blob = reader.GetOracleBlob(i))
                    {
                        return blob.Length * 2 > room ? (null, null) : (blob.Length == 0 ? "" : SharedValue.FromBytes(blob.Value), null);
                    }
                case OracleSourceForm.Bytes:
                    return (SharedValue.FromBytes(reader.GetOracleBinary(i).Value), null);
                default:
                    throw new ArgumentOutOfRangeException(nameof(column), column.Form, "Unknown form.");
            }
        }

        // The server keeps what the column's type says. Only NUMBER(*,s) has no exact limit.
        // ~ and -~ are infinite, which the server stores only for a program that writes the bytes of a number itself.
        internal static (string? Text, string? Problem) Number(SharedType type, string text)
            => text.Contains('~') ? (text, "it is infinite") : type is { Kind: SharedTypeKind.Decimal, Precision: null } ? (text, null) : Shared(type, text);

        // text: of OracleSourceColumns' formats. The digits of a second that the shared type doesn't have are cut, as the review says.
        internal static (string? Text, string? Problem) Moment(SharedType type, string text)
        {
            if (text[0] == '-')
            {
                return (text, "it is before the year 1");
            }
            text = text[1..];
            // Behind 2026-01-22 15:19:01.
            const int PointAt = 19;
            if (text.Length > PointAt && text[PointAt] == '.')
            {
                var end = PointAt + 1;
                while (end < text.Length && char.IsAsciiDigit(text[end]))
                {
                    end++;
                }
                var fraction = text[(PointAt + 1)..Math.Min(end, PointAt + 1 + type.FractionDigits!.Value)].TrimEnd('0');
                text = text[..PointAt] + (fraction.Length == 0 ? "" : "." + fraction) + text[end..];
            }
            return Shared(type, text);
        }

        private static (string? Text, string? Problem) Text(string text) => Shared(AnyText, text);

        private static readonly SharedType AnyText = SharedType.Text();

        private static (string? Text, string? Problem) Shared(SharedType type, string text)
        {
            var (shared, problem) = SharedValue.Read(type, text);
            return (shared ?? text, problem);
        }
    }
}

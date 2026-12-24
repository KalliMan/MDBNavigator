using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;

namespace MDBNavigator.Providers.SqlServer
{
    // A column on its way from another database type into a column of SQL Server, new or existing. Pure.
    internal sealed class SqlServerTransferColumn
    {
        internal SqlServerTransferColumn(SharedColumn source, SqlServerEditColumn target)
        {
            Source = source;
            Target = target;
            Import = new SqlServerImportColumn(target);
        }

        internal SharedColumn Source { get; }
        internal SqlServerEditColumn Target { get; }
        // Checks and writes the value, by the rules of Import CSV for a column that exists.
        internal SqlServerImportColumn Import { get; }

        // The shared text as Import takes it, or why the target can't have the value: a clause without the value and without a
        // full stop, for TransferValueException. Both null: NULL.
        internal (string? Text, string? Problem) ToImport(string? value)
        {
            if (value is null)
            {
                return (null, Target.Column.IsNullable ? null : "the target's column takes no NULL");
            }
            if (Source.Type.Kind == SharedTypeKind.Text && SqlServerTransferSql.WrittenAs(Target.Kind) is { } type)
            {
                // Import CSV would take ' 007' for 7. Here a text that isn't the value's own would come back as another one.
                return SharedValue.Read(type, value).Text == value ? (Prepared(value), null)
                    : (null, $"the text isn't written exactly as a value of the target's type {Target.Type} is");
            }
            return (Prepared(value), null);
        }

        private string Prepared(string value) => Target.Kind switch
        {
            // Import CSV reads bytes as SQL Server writes them.
            SqlServerEditKind.Bytes => "0x" + value,
            // bit to a whole number, as SQL Server itself converts it.
            SqlServerEditKind.Integer when Source.Type.Kind == SharedTypeKind.Boolean => value == "true" ? "1" : "0",
            // 1E+17 is a whole number, which Import CSV takes only in plain digits.
            SqlServerEditKind.Integer when Source.Type.Kind is SharedTypeKind.Float32 or SharedTypeKind.Float64 => SqlServerImportColumn.PlainDigits(value) ?? value,
            SqlServerEditKind.DateTime2 or SqlServerEditKind.DateTime or SqlServerEditKind.SmallDateTime when Source.Type.Kind == SharedTypeKind.Instant => InUtc(value),
            _ => value
        };

        // The moment as a DateTime in UTC, for a column that keeps no offset. Import CSV refuses an offset
        // there; here the review has said it. Done in the app, with the text's own offset, so that no setting of
        // the session or the computer has a say. Exact: an offset is whole minutes, and .NET's ticks are the seven digits of a second
        // that a shared text can have. It can't leave the years 0001 to 9999: SharedValue takes only an Instant whose moment in UTC
        // is in them.
        private static string InUtc(string value)
            => SharedValue.FromDateTime(DateTimeOffset.ParseExact(value, "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture).UtcDateTime);
    }
}

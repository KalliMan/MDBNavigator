using Microsoft.Data.SqlTypes;
using System.Data.SqlTypes;
using System.Globalization;
using System.Text.Json;

namespace MDBNavigator.Providers.SqlServer
{
    // Result cells are sent to the browser as JSON. This turns each value SqlClient reads into something JSON can carry
    // without losing information, written the way SQL Server writes it: values JavaScript can't hold exactly (bigint,
    // decimal, money) become text, binary becomes 0x hex, dates and times have the same layout as PostgreSQL's so
    // sorting by text works.
    // Keep in sync with the UI type CellValue (mdb-navigator-ui/src/models/databaseCommand/result/cellValue.ts):
    // every shape produced here must be one of its cases.
    internal static class SqlServerCellValue
    {
        public static object? From(object? value) => value switch
        {
            null or DBNull => null,
            INullable { IsNull: true } => null,
            // Up to 38 digits, more than a .NET decimal holds, so decimal and numeric are read as SqlDecimal.
            SqlDecimal d => d.ToString(),
            SqlMoney m => Money(m.Value),
            // sql_variant is read with GetSqlValue, which gives these for some base types.
            SqlDateTime dt => From(dt.Value),
            SqlInt64 l => From(l.Value),
            SqlInt32 n => n.Value,
            SqlInt16 n => n.Value,
            SqlByte n => n.Value,
            SqlBoolean b => b.Value,
            SqlDouble d => d.Value,
            SqlSingle f => f.Value,
            SqlString s => s.Value,
            SqlBinary b => From(b.Value),
            SqlGuid g => From(g.Value),
            // datetime, datetime2 and smalldatetime: PostgreSQL's timestamp layout; fraction digits dropped when zero.
            // A date inside a sql_variant arrives as a DateTime too (GetSqlValue), so it reads 2026-01-22 00:00:00.
            DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            // In the offset it was stored with; converting to UTC would lose it.
            DateTimeOffset dto => dto.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeSpan t => TimeOnly.FromTimeSpan(t).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            // Upper case, as SQL Server writes it.
            Guid g => g.ToString("D").ToUpperInvariant(),
            byte[] bytes => "0x" + Convert.ToHexString(bytes),
            // SQL Server 2025's json, if SqlClient gives it as SqlJson; vector as its JSON array.
            SqlJson j => j.Value,
            SqlVector<float> v => JsonSerializer.Serialize(v.Memory.ToArray()),
            string or bool or byte or short or int or float or double => value,
            long or decimal => Convert.ToString(value, CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)
        };

        // money and smallmoney as SSMS shows them: at least two decimals, the other two only when not zero (12.34, 2171.2942).
        public static string Money(decimal value) => value.ToString("0.00##", CultureInfo.InvariantCulture);
    }
}

using MDBNavigator.Providers.Abstractions.Queries;
using MySqlConnector;
using System.Globalization;
using System.Text.Json;

namespace MDBNavigator.Providers.MySql
{
    // Result cells are sent to the browser as JSON. This turns each value MySqlConnector reads into something JSON can carry
    // without losing information, written the way MySQL writes it (spec, "Running scripts": the table of cell values): values
    // JavaScript can't hold exactly (bigint, decimal) become text, binary becomes 0x hex, dates and times have the same layout
    // as PostgreSQL's so sorting by text works (the one exception, time, is sorted by the UI's rowView.ts).
    // Keep in sync with the UI type CellValue (mdb-navigator-ui/src/models/databaseCommand/result/cellValue.ts):
    // every shape produced here must be one of its cases.
    // The same values come from MySQL and MariaDB. What MariaDB has under another name arrives as what the driver calls it:
    // json is longtext, uuid, inet4 and inet6 are char, and vector is bytes (MySQL 9's vector is a ReadOnlyMemory<float>).
    internal static class MySqlCellValue
    {
        // The value of column `ordinal` in the reader's current row, as the driver gives it before From: NULL is null, and a
        // decimal is its exact text (GetValue and GetString throw FormatException above 28 digits, a decimal(65,30) has up to 65).
        // The type is the column's, from ((MySqlDbColumn)reader.GetColumnSchema()[i]).ProviderType.
        public static object? ReadRaw(MySqlDataReader reader, int ordinal, MySqlDbType type) =>
            reader.IsDBNull(ordinal) ? null
            : type is MySqlDbType.Decimal or MySqlDbType.NewDecimal ? reader.GetMySqlDecimal(ordinal).ToString()
            : reader.GetValue(ordinal);

        public static object? From(object? value, MySqlDbType type) => value switch
        {
            null or DBNull => null,
            // Never ToString() or GetDateTime(): 0000-00-00 and 2026-00-00 are real values here.
            MySqlDateTime d when type == MySqlDbType.Date => Date(d),
            MySqlDateTime d => Date(d) + string.Create(CultureInfo.InvariantCulture, $" {d.Hour:00}:{d.Minute:00}:{d.Second:00}") + Fraction(d.Microsecond),
            TimeSpan t => Time(t),
            byte[] bytes => "0x" + Convert.ToHexString(bytes),
            ReadOnlyMemory<float> v => JsonSerializer.Serialize(v.ToArray()),
            string or sbyte or byte or short or ushort or int or uint or float or double or bool => value,
            // long and ulong: more than a JavaScript number holds exactly.
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)
        };

        private static string Date(MySqlDateTime d) => string.Create(CultureInfo.InvariantCulture, $"{d.Year:0000}-{d.Month:00}-{d.Day:00}");

        // -838:59:59 to 838:59:58.999999: the hours go past 24, with at least two digits.
        private static string Time(TimeSpan t)
        {
            var abs = t.Duration();
            return string.Create(CultureInfo.InvariantCulture, $"{(t < TimeSpan.Zero ? "-" : "")}{(long)abs.TotalHours:00}:{abs.Minutes:00}:{abs.Seconds:00}")
                + Fraction((int)(abs.Ticks % TimeSpan.TicksPerSecond / 10));
        }

        // Six digits of microseconds without the zeros at the end, and nothing when it is 0, as PostgreSQL writes it.
        private static string Fraction(int microseconds) =>
            microseconds == 0 ? "" : "." + microseconds.ToString("000000", CultureInfo.InvariantCulture).TrimEnd('0');

        // The type's name as MySQL writes it. The server doesn't say which size a text or a blob has, so all four are one name.
        public static string TypeName(MySqlDbType type) => type switch
        {
            MySqlDbType.Byte => "tinyint",
            MySqlDbType.UByte => "tinyint unsigned",
            MySqlDbType.Int16 => "smallint",
            MySqlDbType.UInt16 => "smallint unsigned",
            MySqlDbType.Int24 => "mediumint",
            MySqlDbType.UInt24 => "mediumint unsigned",
            MySqlDbType.Int32 => "int",
            MySqlDbType.UInt32 => "int unsigned",
            MySqlDbType.Int64 => "bigint",
            MySqlDbType.UInt64 => "bigint unsigned",
            MySqlDbType.Decimal or MySqlDbType.NewDecimal => "decimal",
            MySqlDbType.String => "char",
            MySqlDbType.TinyText or MySqlDbType.Text or MySqlDbType.MediumText or MySqlDbType.LongText => "text",
            MySqlDbType.TinyBlob or MySqlDbType.Blob or MySqlDbType.MediumBlob or MySqlDbType.LongBlob => "blob",
            MySqlDbType.Newdate => "date",
            _ => type.ToString().ToLowerInvariant()
        };

        // json is a string to .NET, and the dates and times are driver types, so the .NET type alone would say Text and Other.
        public static DbTypeCategory CategoryOf(Type clrType, MySqlDbType type) => type switch
        {
            MySqlDbType.JSON => DbTypeCategory.Json,
            MySqlDbType.Date or MySqlDbType.Newdate or MySqlDbType.DateTime or MySqlDbType.Timestamp or MySqlDbType.Time => DbTypeCategory.DateTime,
            MySqlDbType.Vector => DbTypeCategory.Other,
            _ => DbTypeCategories.FromClrType(clrType)
        };
    }
}

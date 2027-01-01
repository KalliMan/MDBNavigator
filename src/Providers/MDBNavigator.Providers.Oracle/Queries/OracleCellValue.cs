using MDBNavigator.Providers.Abstractions.Queries;
using Oracle.ManagedDataAccess.Client;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // Result cells are sent to the browser as JSON. This turns each value of Oracle's into something JSON can carry without losing
    // information, written the way Oracle writes it (spec, the table of cell values).
    // Keep in sync with the UI type CellValue (mdb-navigator-ui/src/models/databaseCommand/result/cellValue.ts): every shape produced
    // here must be one of its cases.
    // Values are read only through the driver's own types (spec, decision 14): .NET's decimal, DateTime and TimeSpan can't hold all of them.
    internal static class OracleCellValue
    {
        // Values of this size or less are always read whole: numbers, dates, short text. Only big values are cut.
        private const int SmallValueBytes = 1024;

        // What a value other than text and binary counts toward the row's bytes: about what the server sends for most of them.
        private const int FixedValueBytes = 8;

        // How much of a CLOB or BLOB comes with its row. Without it, every one of them costs two round trips more.
        internal const int LobPrefetch = 4000;

        // How much of a LONG or LONG RAW comes with its row; -1: all of it. It must be said before the query: read in pieces, the driver
        // gives a part of the value as if it were all (tried). One more than a cell can have shows that it is longer.
        internal static int LongFetch(int? maxRowBytes) => maxRowBytes is { } max ? Math.Max(max, SmallValueBytes) + 1 : -1;

        // One column of a result set, as the driver describes it.
        internal sealed record Column(string Name, OracleDbType Type, int Precision, int Scale, string TypeText)
        {
            internal ColumnInfo Info => new(Name, CategoryOf(Type), TypeText);

            // A number that a JavaScript number holds exactly.
            internal bool IsSmallNumber => Type is OracleDbType.Int16 or OracleDbType.Int32 or OracleDbType.Int64 or OracleDbType.Decimal or OracleDbType.Byte
                && Scale <= 0 && Precision - Scale <= 9;
        }

        internal static Column[] ColumnsOf(OracleDataReader reader)
        {
            var columns = new Column[reader.FieldCount];
            var schema = reader.GetSchemaTable()!;
            for (var i = 0; i < columns.Length; i++)
            {
                var row = schema.Rows[i];
                var type = (OracleDbType)Convert.ToInt32(row["ProviderType"], CultureInfo.InvariantCulture);
                var precision = row["NumericPrecision"] is DBNull ? 0 : Convert.ToInt32(row["NumericPrecision"], CultureInfo.InvariantCulture);
                var scale = row["NumericScale"] is DBNull ? 0 : Convert.ToInt32(row["NumericScale"], CultureInfo.InvariantCulture);
                columns[i] = new Column(reader.GetName(i), type, precision, scale, TypeText(type, precision, scale, row["UdtTypeName"] as string, reader.GetDataTypeName(i)));
            }
            return columns;
        }

        // The type as Oracle writes it. A text's length isn't in it: the driver doesn't say whether it counts bytes or characters.
        internal static string TypeText(OracleDbType type, int precision, int scale, string? userType, string driversName) => type switch
        {
            // 127: any scale, which the driver also says of FLOAT and of an expression.
            OracleDbType.Int16 or OracleDbType.Int32 or OracleDbType.Int64 or OracleDbType.Decimal or OracleDbType.Double or OracleDbType.Single or OracleDbType.Byte
                => precision == 0 || scale == 127 ? "NUMBER" : scale == 0 ? $"NUMBER({precision})" : $"NUMBER({precision},{scale})",
            OracleDbType.BinaryFloat => "BINARY_FLOAT",
            OracleDbType.BinaryDouble => "BINARY_DOUBLE",
            OracleDbType.TimeStamp => $"TIMESTAMP({scale})",
            OracleDbType.TimeStampTZ => $"TIMESTAMP({scale}) WITH TIME ZONE",
            OracleDbType.TimeStampLTZ => $"TIMESTAMP({scale}) WITH LOCAL TIME ZONE",
            OracleDbType.IntervalDS => $"INTERVAL DAY({precision}) TO SECOND({scale})",
            OracleDbType.IntervalYM => $"INTERVAL YEAR({precision}) TO MONTH",
            OracleDbType.LongRaw => "LONG RAW",
            OracleDbType.NVarchar2 => "NVARCHAR2",
            OracleDbType.RefCursor => "CURSOR",
            OracleDbType.Object or OracleDbType.Array or OracleDbType.Ref => userType ?? "OBJECT",
            // VECTOR(3, FLOAT32); everything else is Oracle's word in another case.
            _ => driversName.ToUpperInvariant()
        };

        internal static DbTypeCategory CategoryOf(OracleDbType type) => type switch
        {
            OracleDbType.Byte or OracleDbType.Int16 or OracleDbType.Int32 or OracleDbType.Int64 or OracleDbType.Decimal or OracleDbType.Single
                or OracleDbType.Double or OracleDbType.BinaryFloat or OracleDbType.BinaryDouble => DbTypeCategory.Number,
            OracleDbType.Boolean => DbTypeCategory.Boolean,
            OracleDbType.Date or OracleDbType.TimeStamp or OracleDbType.TimeStampTZ or OracleDbType.TimeStampLTZ => DbTypeCategory.DateTime,
            OracleDbType.Char or OracleDbType.NChar or OracleDbType.Varchar2 or OracleDbType.NVarchar2 or OracleDbType.Clob or OracleDbType.NClob
                or OracleDbType.Long or OracleDbType.XmlType => DbTypeCategory.Text,
            OracleDbType.Json or OracleDbType.ArrayAsJson or OracleDbType.ObjectAsJson => DbTypeCategory.Json,
            OracleDbType.Raw or OracleDbType.LongRaw or OracleDbType.Blob => DbTypeCategory.Binary,
            _ => DbTypeCategory.Other
        };

        // One row's values, in column order, and the bytes they count for, for the batch's size.
        internal static (object?[] Row, long Bytes) ReadRow(OracleDataReader reader, Column[] columns, int? maxRowBytes)
        {
            var row = new object?[columns.Length];
            long rowBytes = 0;
            for (var i = 0; i < columns.Length; i++)
            {
                var left = maxRowBytes.HasValue ? Math.Max(maxRowBytes.Value - rowBytes, SmallValueBytes) : long.MaxValue;
                (row[i], var size) = Read(reader, i, columns[i], left);
                rowBytes += size;
            }
            return (row, rowBytes);
        }

        // left: how many bytes this value may have; a longer one is cut.
        internal static (object? Value, long Bytes) Read(OracleDataReader reader, int i, Column column, long left)
        {
            if (column.Type == OracleDbType.RefCursor)
            {
                // Each is a cursor open in the server, which allows a session some hundred (OPEN_CURSORS), so it is closed at once.
                if (!reader.IsDBNull(i))
                {
                    reader.GetOracleRefCursor(i).Dispose();
                }
                return ("[cursor]", FixedValueBytes);
            }
            if (reader.IsDBNull(i))
            {
                return (null, 0);
            }
            switch (column.Type)
            {
                case OracleDbType.Clob or OracleDbType.NClob:
                    using (var clob = reader.GetOracleClob(i))
                    {
                        // Its Length is in bytes of UTF-16. A character has at least one byte in UTF-8, so more characters than
                        // bytes left is too long in any case, and only its beginning is read.
                        var chars = clob.Length / 2;
                        return chars > left ? Cut(ReadStart(clob.Read), chars) : Text(chars == 0 ? "" : clob.Value, left);
                    }
                case OracleDbType.Long:
                    var text = reader.GetOracleString(i).Value;
                    // How long it really is, nobody knows without reading it.
                    return text.Length > left ? ($"{Preview(text)}… [cut]", SmallValueBytes) : Text(text, left);
                case OracleDbType.XmlType:
                    using (var xml = reader.GetOracleXmlType(i))
                    {
                        return Text(xml.Value, left);
                    }
                case OracleDbType.Char or OracleDbType.NChar or OracleDbType.Varchar2 or OracleDbType.NVarchar2 or OracleDbType.Json
                    or OracleDbType.ArrayAsJson or OracleDbType.ObjectAsJson:
                    return Text(reader.GetOracleString(i).Value, left);
                case OracleDbType.Blob:
                    using (var blob = reader.GetOracleBlob(i))
                    {
                        return blob.Length > left ? (CutCellText.For(null, blob.Length), SmallValueBytes) : Binary(blob.Length == 0 ? [] : blob.Value, left);
                    }
                case OracleDbType.Raw:
                    return Binary(reader.GetOracleBinary(i).Value, left);
                case OracleDbType.LongRaw:
                    var raw = reader.GetOracleBinary(i).Value;
                    return raw.Length > left ? ("[too large to show]", SmallValueBytes) : Binary(raw, left);
                case OracleDbType.Date:
                    var date = reader.GetOracleDate(i);
                    return (Moment(date.Year, date.Month, date.Day, date.Hour, date.Minute, date.Second, 0, 0), FixedValueBytes);
                case OracleDbType.TimeStamp:
                    var stamp = reader.GetOracleTimeStamp(i);
                    return (Moment(stamp.Year, stamp.Month, stamp.Day, stamp.Hour, stamp.Minute, stamp.Second, stamp.Nanosecond, column.Scale), FixedValueBytes);
                case OracleDbType.TimeStampLTZ:
                    var local = reader.GetOracleTimeStampLTZ(i);
                    return (Moment(local.Year, local.Month, local.Day, local.Hour, local.Minute, local.Second, local.Nanosecond, column.Scale), FixedValueBytes);
                case OracleDbType.TimeStampTZ:
                    var zoned = reader.GetOracleTimeStampTZ(i);
                    return ($"{Moment(zoned.Year, zoned.Month, zoned.Day, zoned.Hour, zoned.Minute, zoned.Second, zoned.Nanosecond, column.Scale)} {zoned.TimeZone}", FixedValueBytes);
                case OracleDbType.IntervalDS:
                    var span = reader.GetOracleIntervalDS(i);
                    return (DaySpan(span.ToString(), span.Nanoseconds), FixedValueBytes);
                case OracleDbType.IntervalYM:
                    return (reader.GetOracleIntervalYM(i).ToString(), FixedValueBytes);
                case OracleDbType.BinaryFloat:
                    var single = reader.GetFloat(i);
                    return (float.IsFinite(single) ? single : single.ToString(CultureInfo.InvariantCulture), FixedValueBytes);
                case OracleDbType.BinaryDouble:
                    var number = reader.GetDouble(i);
                    return (double.IsFinite(number) ? number : number.ToString(CultureInfo.InvariantCulture), FixedValueBytes);
                case OracleDbType.Boolean:
                    return (reader.GetBoolean(i), FixedValueBytes);
                case OracleDbType.BFile:
                    // Only where it is: the file itself is never read.
                    return (FileText(reader, i), FixedValueBytes);
                case OracleDbType.Object or OracleDbType.Array or OracleDbType.Ref:
                    // The driver reads these only into classes made for them.
                    return ($"[{column.TypeText}]", FixedValueBytes);
                default:
                    if (CategoryOf(column.Type) == DbTypeCategory.Number)
                    {
                        var value = reader.GetOracleDecimal(i);
                        return (column.IsSmallNumber ? value.ToInt32() : value.ToString(), FixedValueBytes);
                    }
                    // VECTOR, as Oracle writes it: a JSON array.
                    return Text(reader.GetOracleValue(i).ToString() ?? "", left);
            }
        }

        // The driver asks the server for the directory, which may not exist or not be the user's to see.
        private static string FileText(OracleDataReader reader, int i)
        {
            try
            {
                using var file = reader.GetOracleBFile(i);
                return $"{file.DirectoryName}/{file.FileName}";
            }
            catch (OracleException)
            {
                return "[BFILE]";
            }
        }

        // "-0044-03-15 01:02:03" before year 1. digits: of the second's fraction, all that the column keeps.
        internal static string Moment(int year, int month, int day, int hour, int minute, int second, int nanosecond, int digits)
        {
            var text = string.Create(CultureInfo.InvariantCulture,
                $"{(year < 0 ? "-" : "")}{Math.Abs(year):0000}-{month:00}-{day:00} {hour:00}:{minute:00}:{second:00}");
            return digits is > 0 and <= 9 ? $"{text}.{nanosecond.ToString("000000000", CultureInfo.InvariantCulture)[..digits]}" : text;
        }

        // The driver writes a fraction of fewer than nine digits without the zeros in front of it: .05 as .50 (tried). text: the driver's.
        internal static string DaySpan(string text, int nanoseconds)
        {
            var point = text.IndexOf('.');
            return point < 0 ? text : text[..(point + 1)] + Math.Abs(nanoseconds).ToString("000000000", CultureInfo.InvariantCulture)[..(text.Length - point - 1)];
        }

        private static (object Value, long Bytes) Text(string text, long left)
        {
            long size = Encoding.UTF8.GetByteCount(text);
            return size > SmallValueBytes && size > left ? Cut(text, size) : (text, size);
        }

        private static (object Value, long Bytes) Binary(byte[] bytes, long left)
            => bytes.Length > SmallValueBytes && bytes.Length > left ? (CutCellText.For(null, bytes.Length), SmallValueBytes) : (Convert.ToHexString(bytes), bytes.Length);

        private static (object Value, long Bytes) Cut(string start, long size)
        {
            var text = CutCellText.For(Preview(start), size);
            return (text, text.Length);
        }

        // The beginning of a text, not ending in half of a surrogate pair.
        private static string Preview(string text)
        {
            var length = Math.Min(text.Length, CutCellText.PreviewChars);
            return text[..(length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
        }

        private static string ReadStart(Func<char[], int, int, int> read)
        {
            var buffer = new char[CutCellText.PreviewChars];
            var length = 0;
            while (length < buffer.Length && read(buffer, length, buffer.Length - length) is > 0 and var got)
            {
                length += got;
            }
            return new string(buffer, 0, length);
        }
    }
}

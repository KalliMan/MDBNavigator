using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Microsoft.Data.SqlClient;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MDBNavigator.Providers.SqlServer
{
    // The rows of one SELECT as shared values, read with SqlClient's synchronous calls (SqlServerQueryRunner says why).
    // - Numbers, dates, bit and uniqueidentifier come as they are, so nothing depends on the session's language or date format.
    // - Every text comes as its bytes and becomes characters here. SqlClient's own reading puts U+FFFD in the place of half a
    //   character in nchar and nvarchar, and another character in the place of bytes that are none, both without an error (tried).
    internal sealed class SqlServerSourceValues
    {
        // Characters of a row's texts and bytes, two for a byte. A row is held in memory whole, as text and once more in the writing
        // half, and two copies can run at once. The same number as PostgresCopyText.MaxRowChars.
        internal const int MaxRowChars = 32 * 1024 * 1024;

        // What a sql_variant's first column says about its second, besides a code page.
        private const int Utf16 = 0;
        private const int Double = -8;
        private const int Single = -4;

        private const int FirstBufferBytes = 16 * 1024;

        private readonly SharedTable _table;
        private readonly IReadOnlyList<SharedColumn> _columns;
        private readonly IReadOnlyList<SqlServerSourceColumnRow> _sources;
        private readonly int _maxRowChars;
        private byte[] _buffer = new byte[FirstBufferBytes];
        private long _rowChars;

        // columns: of the table, in the order of the SELECT, and sources: their catalog rows. maxRowChars: another number in tests only.
        public SqlServerSourceValues(SharedTable table, IReadOnlyList<SharedColumn> columns, IReadOnlyList<SqlServerSourceColumnRow> sources, int maxRowChars = MaxRowChars)
        {
            _table = table;
            _columns = columns;
            _sources = sources;
            _maxRowChars = maxRowChars;
        }

        // The rows read so far.
        public long Rows { get; private set; }

        // What the last row's texts and bytes have, as MaxRowChars counts them.
        public long RowChars => _rowChars;

        // Named in the table's order and without ORDER BY: only their number names the rows of a table without a key.
        internal static string Select(SharedTable table, IEnumerable<SqlServerSourceColumnRow> sources)
            => $"SELECT {string.Join(", ", sources.Select(Selected))} FROM {SqlServerIdentifier.Qualified(table.Schema, table.Name)}";

        // One column of the SELECT, but two for a sql_variant.
        internal static string Selected(SqlServerSourceColumnRow source)
        {
            var name = SqlServerIdentifier.Quote(source.Name);
            // For text of n bytes, so that short values don't travel as long ones.
            var bytes = source.MaxLength > 0 ? string.Create(CultureInfo.InvariantCulture, $"varbinary({source.MaxLength})") : "varbinary(max)";
            return source.Kind switch
            {
                SqlServerEditKind.UnicodeText => source.BaseTypeName == "ntext" ? AsText(name) : $"CONVERT({bytes}, {name})",
                SqlServerEditKind.AnsiText => source.BaseTypeName == "text" ? $"CONVERT(varbinary(max), CONVERT(varchar(max), {name}))" : $"CONVERT({bytes}, {name})",
                SqlServerEditKind.Bytes when source.BaseTypeName == "image" => $"CONVERT(varbinary(max), {name})",
                // Style 1 keeps the blanks between elements.
                SqlServerEditKind.Xml => AsText(name, ", 1"),
                SqlServerEditKind.HierarchyId or SqlServerEditKind.ClrBytes or SqlServerEditKind.Other => AsText(name),
                SqlServerEditKind.Variant => Variant(name),
                _ => name
            };
        }

        // What SQL Server's own conversion to text gives.
        private static string AsText(string value, string style = "") => $"CONVERT(varbinary(max), CONVERT(nvarchar(max), {value}{style}))";

        // Which of the forms the value's bytes have, then the bytes.
        // SQL Server cuts what it converts from a sql_variant to nvarchar(max) after 4,000 characters, without an error (tried with
        // the longest value of every type), so whatever can be longer is made another type first:
        // - A varchar text comes as its own bytes, in the code page of its own collation.
        // - Bytes become varbinary before they become text, two characters for each.
        // - float and real as numbers: as text SQL Server gives 6 digits, or 17 that nobody typed (1.0000000000000001e-001).
        // - The rest as SQL Server writes it, with the styles that lose nothing: dates as in ISO, money with four places, 0x before bytes.
        private static string Variant(string name)
        {
            var type = $"SQL_VARIANT_PROPERTY({name}, 'BaseType')";
            string Case(string text, string @double, string single, string other)
                => $"CASE WHEN {type} IN (N'char', N'varchar') THEN {text} WHEN {type} = N'float' THEN {@double} WHEN {type} = N'real' THEN {single} ELSE {other} END";
            var raw = $"CONVERT(varbinary(8000), {name})";
            var form = Case($"CONVERT(int, COLLATIONPROPERTY(CONVERT(nvarchar(128), SQL_VARIANT_PROPERTY({name}, 'Collation')), 'CodePage'))",
                Double.ToString(CultureInfo.InvariantCulture), Single.ToString(CultureInfo.InvariantCulture), Utf16.ToString(CultureInfo.InvariantCulture));
            var other = $"CASE WHEN {type} IN (N'date', N'time', N'datetime', N'datetime2', N'smalldatetime', N'datetimeoffset') THEN {AsText(name, ", 121")}"
                + $" WHEN {type} IN (N'money', N'smallmoney') THEN {AsText(name, ", 2")} WHEN {type} IN (N'binary', N'varbinary') THEN {AsText(raw, ", 1")} ELSE {AsText(name)} END";
            return $"{form}, {Case(raw, raw, raw, other)}";
        }

        // The reader's next row, or null after the last. reader: opened with CommandBehavior.SequentialAccess.
        public string?[]? Next(SqlDataReader reader)
        {
            if (!reader.Read())
            {
                return null;
            }
            Rows++;
            _rowChars = 0;
            var row = new string?[_columns.Count];
            (int Column, string Problem)? refused = null;
            // To the end also after a problem: the message names the row by its key, which can come later.
            for (int i = 0, field = 0; i < row.Length; i++, field++)
            {
                // nvarchar has a collation with a code page too, but its text isn't in it.
                var form = _sources[i].Kind == SqlServerEditKind.AnsiText ? _sources[i].CodePage!.Value : Utf16;
                if (_sources[i].Kind == SqlServerEditKind.Variant)
                {
                    form = reader.IsDBNull(field) ? Utf16 : reader.GetInt32(field);
                    field++;
                }
                if (reader.IsDBNull(field))
                {
                    continue;
                }
                (row[i], var problem) = Read(reader, field, _sources[i], _columns[i].Type, form);
                if (problem is not null)
                {
                    refused ??= (i, problem);
                }
            }
            if (_buffer.Length > FirstBufferBytes * 64)
            {
                _buffer = new byte[FirstBufferBytes];
            }
            return refused is { } first ? throw new TransferValueException(_table, _columns, row, Rows, first.Column, first.Problem) : row;
        }

        // The value, and why its type can't say it, or null. What SharedValue.From... writes is the shared form already.
        private (string Text, string? Problem) Read(SqlDataReader reader, int field, SqlServerSourceColumnRow source, SharedType type, int form)
        {
            switch (source.Kind)
            {
                case SqlServerEditKind.Bit:
                    return (SharedValue.FromBoolean(reader.GetBoolean(field)), null);
                case SqlServerEditKind.Integer:
                    return (SharedValue.FromInteger(source.BaseTypeName switch
                    {
                        "tinyint" => reader.GetByte(field),
                        "smallint" => reader.GetInt16(field),
                        "int" => reader.GetInt32(field),
                        _ => reader.GetInt64(field)
                    }), null);
                // Up to 38 digits, more than a .NET decimal holds.
                case SqlServerEditKind.Decimal:
                    return Checked(type, reader.GetSqlDecimal(field).ToString());
                case SqlServerEditKind.Money:
                    return Checked(type, reader.GetDecimal(field).ToString(CultureInfo.InvariantCulture));
                case SqlServerEditKind.Real:
                    return (SharedValue.FromSingle(reader.GetFloat(field)), null);
                case SqlServerEditKind.Float:
                    return (SharedValue.FromDouble(reader.GetDouble(field)), null);
                case SqlServerEditKind.Date:
                    return (SharedValue.FromDate(reader.GetFieldValue<DateOnly>(field)), null);
                case SqlServerEditKind.Time:
                    return (SharedValue.FromTime(TimeOnly.FromTimeSpan(reader.GetTimeSpan(field))), null);
                case SqlServerEditKind.DateTime or SqlServerEditKind.SmallDateTime or SqlServerEditKind.DateTime2:
                    return (SharedValue.FromDateTime(reader.GetDateTime(field)), null);
                case SqlServerEditKind.DateTimeOffset:
                    return (SharedValue.FromInstant(reader.GetDateTimeOffset(field)), null);
                case SqlServerEditKind.Guid:
                    return (SharedValue.FromUuid(reader.GetGuid(field)), null);
                case SqlServerEditKind.Bytes:
                    return (SharedValue.FromBytes(Bytes(reader, field, 2)), null);
            }
            var bytes = Bytes(reader, field, form == Utf16 ? 0.5 : 1);
            if (form is Double or Single)
            {
                return (form == Double ? SharedValue.FromDouble(BinaryPrimitives.ReadDoubleBigEndian(bytes)) : SharedValue.FromSingle(BinaryPrimitives.ReadSingleBigEndian(bytes)), null);
            }
            var (text, isWhole) = form == Utf16 ? (new string(MemoryMarshal.Cast<byte, char>(bytes)), true) : SqlServerCodePage.Of(form).Decode(bytes);
            if (!isWhole)
            {
                return (text, "it has bytes that are no character of its code page");
            }
            // The blanks that fill up a char.
            return Checked(type, source.BaseTypeName is "char" or "nchar" ? text.TrimEnd(' ') : text);
        }

        private static (string Text, string? Problem) Checked(SharedType type, string text)
        {
            var (value, problem) = SharedValue.Read(type, text);
            return (value ?? text, problem);
        }

        // The value's bytes, good until the next call. charsPerByte: what a byte counts toward the row; at least what it becomes.
        private ReadOnlySpan<byte> Bytes(SqlDataReader reader, int field, double charsPerByte)
        {
            var length = 0;
            int read;
            while ((read = (int)reader.GetBytes(field, length, _buffer, length, _buffer.Length - length)) > 0)
            {
                length += read;
                // Before the rest is read, so a row that is too long is never held.
                if (_rowChars + length * charsPerByte > _maxRowChars)
                {
                    throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                        $"Row {Rows} is too long: as text it has more than {_maxRowChars:N0} characters, the most that a copy to another database type takes in a row (binary data has two a byte)."));
                }
                if (length == _buffer.Length)
                {
                    Array.Resize(ref _buffer, _buffer.Length * 2);
                }
            }
            _rowChars += (long)(length * charsPerByte);
            return _buffer.AsSpan(0, length);
        }
    }
}

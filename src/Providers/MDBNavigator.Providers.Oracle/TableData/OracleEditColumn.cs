using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.Oracle
{
    // How a column's values are read, checked, written and compared (OracleEditValue).
    internal enum OracleEditKind
    {
        // NUMBER and FLOAT.
        Number,
        BinaryFloat,
        BinaryDouble,
        // Since 23.
        Boolean,
        // With a time of day.
        Date,
        Timestamp,
        TimestampTz,
        // Shown and written in UTC.
        TimestampLtz,
        DayInterval,
        YearInterval,
        // CHAR, VARCHAR2, NCHAR, NVARCHAR2.
        Text,
        // CLOB, NCLOB: can't be compared with =.
        LargeText,
        // The type JSON, since 21. JSON in a text column is a text.
        Json,
        // RAW: read-only, but it can be in a key.
        Raw,
        // BLOB, LONG RAW: read-only.
        LargeBinary,
        // Any other type: read-only.
        Other
    }

    // A column of the primary key, from ALL_CONS_COLUMNS, with the constraint's STATUS.
    internal sealed class OracleEditKeyRow
    {
        public string Name { get; init; } = "";
        public int Position { get; init; }
        public string Status { get; init; } = "";
    }

    // The table's row of ALL_TABLES. YES, NO; Temporary: Y, N.
    internal sealed class OracleEditTableRow
    {
        public string Temporary { get; init; } = "";
        public string External { get; init; } = "";
        public string? ReadOnly { get; init; }
        public int MaterializedViews { get; init; }
    }

    internal sealed class OracleEditColumn
    {
        internal OracleEditColumn(OracleColumnRow row, int? keyPosition)
        {
            Name = row.ColumnName;
            Written = OracleIdentifier.Write(row.ColumnName);
            Kind = KindOf(row.DataType, row.TypeOwner);
            TypeText = OracleTypeText.Of(row);
            IsNational = row.DataType is "NCHAR" or "NVARCHAR2" or "NCLOB";
            IsFixedLength = row.DataType is "CHAR" or "NCHAR";
            IsFloat = row.DataType == "FLOAT";
            Precision = row.Precision;
            Scale = row.Scale;
            MaxCharacters = Kind == OracleEditKind.Text && (row.CharUsed == "C" || IsNational) ? row.CharLength : null;
            MaxBytes = Kind == OracleEditKind.Text ? row.DataLength : null;
            OtherCollation = row.Collation is not (null or "" or "USING_NLS_COMP" or "BINARY");
            // The catalog calls an XMLTYPE column virtual too, because its text is kept in a hidden one. Only a computed column has an expression.
            var isVirtual = row.IsVirtual == "YES" && row.DefaultLength > 0;
            IsVirtual = isVirtual;
            Column = new EditableColumn
            {
                Name = row.ColumnName,
                DataTypeName = Kind == OracleEditKind.TimestampLtz ? TypeText + " (UTC)" : TypeText,
                Category = CategoryOf(Kind, row.DataType),
                IsNullable = row.Nullable == "Y",
                KeyPosition = keyPosition,
                HasDefault = isVirtual || row.IdentityType is not null || row.DefaultLength > 0,
                ReadOnly = isVirtual ? ColumnReadOnlyReason.Generated
                    : row.IdentityType == "ALWAYS" ? ColumnReadOnlyReason.Identity
                    : Kind is OracleEditKind.Raw or OracleEditKind.LargeBinary ? ColumnReadOnlyReason.Binary
                    : Kind == OracleEditKind.Other ? ColumnReadOnlyReason.Unsupported
                    : null
            };
        }

        internal string Name { get; }
        // As Oracle's users write it (OracleIdentifier).
        internal string Written { get; }
        internal OracleEditKind Kind { get; }
        internal EditableColumn Column { get; }
        internal string TypeText { get; }
        // In the national character set, which is always Unicode.
        internal bool IsNational { get; }
        // Filled up with blanks by the server.
        internal bool IsFixedLength { get; }
        internal bool IsFloat { get; }
        internal bool IsVirtual { get; }
        // NUMBER: digits in all. FLOAT: bits. An interval: the digits of its days or years.
        internal int? Precision { get; }
        // NUMBER: after the point, negative for whole tens and hundreds. A timestamp, an interval: the digits of a second.
        internal int? Scale { get; }
        // Text: the room it has. The bytes are those of the column's character set, and count for a column in characters too.
        internal int? MaxCharacters { get; }
        internal int? MaxBytes { get; }
        // COLLATE BINARY_CI and the like (12.2): to = two different texts can then be equal.
        internal bool OtherCollation { get; }

        // Why a row can't be found by this key column; null when it can.
        internal string? KeyProblem => Kind is OracleEditKind.Other ? $"has the type {TypeText}" : null;

        internal static OracleEditKind KindOf(string dataType, string? typeOwner) => dataType switch
        {
            // A type of somebody's can have any name.
            _ when typeOwner is not null => OracleEditKind.Other,
            "NUMBER" or "FLOAT" => OracleEditKind.Number,
            "BINARY_FLOAT" => OracleEditKind.BinaryFloat,
            "BINARY_DOUBLE" => OracleEditKind.BinaryDouble,
            "BOOLEAN" => OracleEditKind.Boolean,
            "DATE" => OracleEditKind.Date,
            "CHAR" or "VARCHAR2" or "NCHAR" or "NVARCHAR2" => OracleEditKind.Text,
            "CLOB" or "NCLOB" => OracleEditKind.LargeText,
            "JSON" => OracleEditKind.Json,
            "RAW" => OracleEditKind.Raw,
            "BLOB" or "LONG RAW" => OracleEditKind.LargeBinary,
            // TIMESTAMP(6) WITH TIME ZONE, INTERVAL DAY(2) TO SECOND(6): the catalog writes the digits into the name.
            _ when dataType.StartsWith("TIMESTAMP", StringComparison.Ordinal) => dataType.EndsWith("WITH LOCAL TIME ZONE", StringComparison.Ordinal) ? OracleEditKind.TimestampLtz
                : dataType.EndsWith("WITH TIME ZONE", StringComparison.Ordinal) ? OracleEditKind.TimestampTz
                : OracleEditKind.Timestamp,
            _ when dataType.StartsWith("INTERVAL DAY", StringComparison.Ordinal) => OracleEditKind.DayInterval,
            _ when dataType.StartsWith("INTERVAL YEAR", StringComparison.Ordinal) => OracleEditKind.YearInterval,
            // LONG, BFILE, ROWID, UROWID, VECTOR, XMLTYPE, ...
            _ => OracleEditKind.Other
        };

        // As the result grid has them (OracleCellValue.CategoryOf).
        private static DbTypeCategory CategoryOf(OracleEditKind kind, string dataType) => kind switch
        {
            OracleEditKind.Number or OracleEditKind.BinaryFloat or OracleEditKind.BinaryDouble => DbTypeCategory.Number,
            OracleEditKind.Boolean => DbTypeCategory.Boolean,
            OracleEditKind.Date or OracleEditKind.Timestamp or OracleEditKind.TimestampTz or OracleEditKind.TimestampLtz => DbTypeCategory.DateTime,
            OracleEditKind.Text or OracleEditKind.LargeText => DbTypeCategory.Text,
            OracleEditKind.Json => DbTypeCategory.Json,
            OracleEditKind.Raw or OracleEditKind.LargeBinary => DbTypeCategory.Binary,
            _ => dataType is "LONG" or "XMLTYPE" or "ROWID" or "UROWID" ? DbTypeCategory.Text : DbTypeCategory.Other
        };
    }

    // The table being edited, from its catalog rows.
    internal sealed class OracleEditTable
    {
        internal OracleEditTable(string schema, string name, OracleEditTableRow table, IEnumerable<OracleColumnRow> columns, IReadOnlyList<OracleEditKeyRow> key, string charset)
        {
            Name = name;
            Written = OracleIdentifier.Write(name);
            WithSchema = $"{OracleIdentifier.Write(schema)}.{Written}";
            Charset = charset;
            var positions = key.ToDictionary(k => k.Name, k => k.Position, StringComparer.Ordinal);
            Columns = columns.Select(row => new OracleEditColumn(row, positions.TryGetValue(row.ColumnName, out var position) ? position : null)).ToList();
            ByName = Columns.ToDictionary(column => column.Name, StringComparer.Ordinal);
            KeyColumns = Columns.Where(column => column.Column.KeyPosition is not null).OrderBy(column => column.Column.KeyPosition).ToList();
            var unknown = key.FirstOrDefault(k => !ByName.ContainsKey(k.Name));
            ReadOnlyReason =
                table.Temporary == "Y" ? "This is a temporary table: each session sees only its own rows in it, so there is nothing to show or change here."
                : table.External == "YES" ? "This is an external table: its rows are in a file outside the database, so they can't be changed here."
                : table.MaterializedViews > 0 ? "This is a materialized view: Oracle fills it from its query, so its rows can't be changed here."
                : table.ReadOnly == "YES" ? "This table is switched to read-only (ALTER TABLE ... READ ONLY), so its rows can't be changed here."
                : key.Any(k => k.Status != "ENABLED") ? "The table's primary key is disabled, so two rows can have the same one, and they can't be changed here."
                : unknown is not null ? $"The primary key column {unknown.Name} isn't one of the table's plain columns, so a row can't be told from the others and can't be changed here."
                : KeyColumns.FirstOrDefault(column => column.KeyProblem is not null) is { } problem
                    ? $"The primary key column \"{problem.Name}\" {problem.KeyProblem}, so a row can't be told from the others and can't be changed here."
                : null;
        }

        internal string Name { get; }
        internal string Written { get; }
        // For the statements that the app runs: a trigger can change the session's schema, and the next change would go to that one's table of the same name.
        internal string WithSchema { get; }
        // The server's character set; "" when it isn't known.
        internal string Charset { get; }
        // Every character fits into it.
        internal bool IsUnicode => Charset is "AL32UTF8" or "UTF8";
        internal IReadOnlyList<OracleEditColumn> Columns { get; }
        internal IReadOnlyDictionary<string, OracleEditColumn> ByName { get; }
        // In key order.
        internal IReadOnlyList<OracleEditColumn> KeyColumns { get; }
        // Why the rows can't be changed, when that isn't a missing primary key.
        internal string? ReadOnlyReason { get; }
        internal bool IsEditable => KeyColumns.Count > 0 && ReadOnlyReason is null;
    }
}

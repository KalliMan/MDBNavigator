using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableData;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // How a column's values are read, checked, written and compared (MySqlEditValue).
    internal enum MySqlEditKind
    {
        // tinyint to bigint, signed or not.
        Integer,
        Decimal,
        Float,
        Double,
        Bit,
        Year,
        Date,
        DateTime,
        Timestamp,
        Time,
        // char, varchar and the text types, in their column's character set; also MariaDB's json, which is longtext.
        Text,
        Enum,
        Set,
        // MySQL's json.
        Json,
        // MariaDB's uuid, inet4 and inet6: the server reads the text and compares the values.
        Typed,
        // binary, varbinary, the blob types and MariaDB's vector: read-only, but they can be in a key.
        Binary,
        // geometry and the other spatial types: read-only.
        Spatial,
        // MySQL's vector: read-only.
        Vector,
        // Any other type: read-only.
        Other
    }

    // One row of the column query (MySqlTableEditor), as information_schema.COLUMNS has it.
    internal sealed class MySqlEditColumnRow
    {
        public string Name { get; init; } = "";
        // DATA_TYPE: "int", "varchar", "enum"…
        public string DataType { get; init; } = "";
        // COLUMN_TYPE: "int unsigned", "varchar(20)", "enum('a','b')".
        public string ColumnType { get; init; } = "";
        public string? CharacterSet { get; init; }
        // Only for a copy or an import (MySqlCopyCatalog).
        public string? Collation { get; init; }
        public bool IsNullable { get; init; }
        public string? ColumnDefault { get; init; }
        public string Extra { get; init; } = "";
        public long? NumericScale { get; init; }
        // CHARACTER_MAXIMUM_LENGTH (characters) and CHARACTER_OCTET_LENGTH (bytes).
        public long? MaxLength { get; init; }
        public long? OctetLength { get; init; }
        public long? DateTimePrecision { get; init; }
    }

    internal sealed class MySqlEditColumn
    {
        internal MySqlEditColumn(MySqlEditColumnRow row, int? keyPosition, bool isMariaDb)
        {
            Name = row.Name;
            Quoted = Quote(row.Name);
            Kind = KindOf(row.DataType, isMariaDb);
            // Only the catalog's own names, and only plain ones: it goes into CONVERT(… USING x) unquoted.
            CharacterSet = row.CharacterSet is { } set && set.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? set : "utf8mb4";
            Scale = (int)(row.NumericScale ?? 0);
            FixedDecimals = Kind is MySqlEditKind.Float or MySqlEditKind.Double && row.NumericScale is { } places ? (int)places : null;
            Precision = (int)(row.DateTimePrecision ?? 0);
            // char and varchar have room for characters, the text types for bytes: CHARACTER_MAXIMUM_LENGTH of a tinytext in ucs2
            // is 127 characters, although it takes 255 bytes.
            var countsCharacters = row.DataType.Equals("char", StringComparison.OrdinalIgnoreCase) || row.DataType.Equals("varchar", StringComparison.OrdinalIgnoreCase);
            MaxLength = (countsCharacters ? row.MaxLength : row.OctetLength ?? row.MaxLength) ?? long.MaxValue;
            Members = Kind is MySqlEditKind.Enum or MySqlEditKind.Set ? MembersOf(row.ColumnType) : [];
            var extra = row.Extra.ToLowerInvariant();
            var isGenerated = extra.Contains("virtual generated") || extra.Contains("stored generated");
            IsAutoIncrement = extra.Contains("auto_increment");
            Column = new EditableColumn
            {
                Name = row.Name,
                // A timestamp is shown and written in UTC here (MySqlTableEditor), unlike in a query tab.
                DataTypeName = Kind == MySqlEditKind.Timestamp ? row.ColumnType + " (UTC)" : row.ColumnType,
                Category = CategoryOf(Kind, isMariaDb),
                IsNullable = row.IsNullable,
                KeyPosition = keyPosition,
                // MariaDB writes an explicit or implied DEFAULT NULL as the text NULL; a default text 'NULL' has its quotes.
                HasDefault = isGenerated || IsAutoIncrement || (row.ColumnDefault is { } value && !(isMariaDb && value == "NULL")),
                ReadOnly = isGenerated ? ColumnReadOnlyReason.Generated
                    : Kind is MySqlEditKind.Binary or MySqlEditKind.Spatial ? ColumnReadOnlyReason.Binary
                    : Kind is MySqlEditKind.Vector or MySqlEditKind.Other ? ColumnReadOnlyReason.Unsupported
                    : null
            };
            TypeName = row.DataType;
        }

        internal string Name { get; }
        // `name`.
        internal string Quoted { get; }
        internal MySqlEditKind Kind { get; }
        internal EditableColumn Column { get; }
        // DATA_TYPE, for messages.
        internal string TypeName { get; }
        // The column's character set, for Text, Enum and Set (MySqlEditValue's exact comparison); utf8mb4 for the rest.
        internal string CharacterSet { get; }
        // Decimal: the digits after the point.
        internal int Scale { get; }
        // Float and Double: the D of float(M,D), to which the server rounds; null without one.
        internal int? FixedDecimals { get; }
        // DateTime, Timestamp, Time: the digits of a second's fraction.
        internal int Precision { get; }
        // Text: the characters (char, varchar) or bytes (the text types) it has room for.
        internal long MaxLength { get; }
        // Enum and Set: the values the column takes, exactly as defined.
        internal IReadOnlyList<string> Members { get; }
        internal bool IsAutoIncrement { get; }

        // Why a row can't be found by this key column; null when it can.
        internal string? KeyProblem => Kind is MySqlEditKind.Json or MySqlEditKind.Spatial or MySqlEditKind.Vector or MySqlEditKind.Other
            ? $"has the type {TypeName}" : null;

        internal static MySqlEditKind KindOf(string dataType, bool isMariaDb) => dataType.ToLowerInvariant() switch
        {
            "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" => MySqlEditKind.Integer,
            "decimal" or "numeric" => MySqlEditKind.Decimal,
            "float" => MySqlEditKind.Float,
            "double" or "real" or "double precision" => MySqlEditKind.Double,
            "bit" => MySqlEditKind.Bit,
            "year" => MySqlEditKind.Year,
            "date" => MySqlEditKind.Date,
            "datetime" => MySqlEditKind.DateTime,
            "timestamp" => MySqlEditKind.Timestamp,
            "time" => MySqlEditKind.Time,
            "char" or "varchar" or "tinytext" or "text" or "mediumtext" or "longtext" => MySqlEditKind.Text,
            "enum" => MySqlEditKind.Enum,
            "set" => MySqlEditKind.Set,
            "json" => MySqlEditKind.Json,
            "uuid" or "inet4" or "inet6" => MySqlEditKind.Typed,
            "binary" or "varbinary" or "tinyblob" or "blob" or "mediumblob" or "longblob" => MySqlEditKind.Binary,
            "geometry" or "point" or "linestring" or "polygon" or "multipoint" or "multilinestring" or "multipolygon"
                or "geometrycollection" or "geomcollection" => MySqlEditKind.Spatial,
            // MariaDB sends a vector's bytes, MySQL its numbers (MySqlCellValue).
            "vector" => isMariaDb ? MySqlEditKind.Binary : MySqlEditKind.Vector,
            _ => MySqlEditKind.Other
        };

        // As the result grid has them (MySqlCellValue.CategoryOf).
        private static DbTypeCategory CategoryOf(MySqlEditKind kind, bool isMariaDb) => kind switch
        {
            MySqlEditKind.Integer or MySqlEditKind.Decimal or MySqlEditKind.Float or MySqlEditKind.Double or MySqlEditKind.Bit
                or MySqlEditKind.Year => DbTypeCategory.Number,
            MySqlEditKind.Date or MySqlEditKind.DateTime or MySqlEditKind.Timestamp or MySqlEditKind.Time => DbTypeCategory.DateTime,
            MySqlEditKind.Text or MySqlEditKind.Enum or MySqlEditKind.Set or MySqlEditKind.Typed => DbTypeCategory.Text,
            MySqlEditKind.Json => DbTypeCategory.Json,
            MySqlEditKind.Binary or MySqlEditKind.Spatial => DbTypeCategory.Binary,
            _ => DbTypeCategory.Other
        };

        // The values of enum('a','b''c','d\\e'), as COLUMN_TYPE writes them in every sql_mode: a quote doubled, a backslash and the
        // characters \0, \n, \r and \Z with a backslash before them.
        internal static IReadOnlyList<string> MembersOf(string columnType)
        {
            var members = new List<string>();
            var open = columnType.IndexOf('(');
            if (open < 0)
            {
                return members;
            }
            var i = open + 1;
            while (i < columnType.Length && columnType[i] == '\'')
            {
                var member = new System.Text.StringBuilder();
                i++;
                while (i < columnType.Length)
                {
                    var c = columnType[i];
                    if (c == '\'' && i + 1 < columnType.Length && columnType[i + 1] == '\'')
                    {
                        member.Append('\'');
                        i += 2;
                    }
                    else if (c == '\'')
                    {
                        i++;
                        break;
                    }
                    else if (c == '\\' && i + 1 < columnType.Length)
                    {
                        member.Append(columnType[i + 1] switch { '0' => '\0', 'n' => '\n', 'r' => '\r', 'Z' => '\x1a', var other => other });
                        i += 2;
                    }
                    else
                    {
                        member.Append(c);
                        i++;
                    }
                }
                members.Add(member.ToString());
                if (i < columnType.Length && columnType[i] == ',')
                {
                    i++;
                }
            }
            return members;
        }
    }
}

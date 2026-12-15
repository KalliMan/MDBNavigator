using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.SqlServer
{
    // How a column's values are read, checked and written by the Edit Data tab (SqlServerEditValue).
    internal enum SqlServerEditKind
    {
        Integer, Decimal, Money, Float, Real, Bit, Date, Time, DateTime, SmallDateTime, DateTime2, DateTimeOffset, Guid,
        // nchar, nvarchar, ntext
        UnicodeText,
        // char, varchar, text: in the code page of the column's collation
        AnsiText,
        Xml,
        // binary, varbinary, image, rowversion
        Bytes,
        HierarchyId,
        // geometry, geography and a user's own CLR types: shown as their bytes
        ClrBytes,
        Variant,
        // Encrypted with Always Encrypted: the driver gets the encrypted bytes.
        Encrypted,
        // Every other type (json and vector of SQL Server 2025, and what comes after): shown as text.
        Other
    }

    // One row of SqlServerTableEditor.ColumnsSql: a column as the catalog has it. Init properties, so Dapper fills them.
    internal sealed class SqlServerEditColumnRow : SqlServerTypedColumn
    {
        // null: the table has no column of its own (an edge table can have only those SQL Server adds).
        public string? Name { get; init; }
        // The built-in type under an alias type; TypeName itself for a built-in one; null for a user's own CLR type.
        public string? BaseTypeName { get; init; }
        public string? Collation { get; init; }
        public bool IsAnsiPadded { get; init; }
        // An xml column with an XML schema collection.
        public bool HasXmlSchema { get; init; }
        public bool IsNullable { get; init; }
        public bool IsIdentity { get; init; }
        // Computed, a period or ledger column, or a column set (which shows the sparse columns together).
        public bool IsComputed { get; init; }
        public bool IsEncrypted { get; init; }
        // The login doesn't see the column's values (no UNMASK permission): the column is masked, or computed in a table with
        // a masked one.
        public bool IsMasked { get; init; }
        public bool HasDefault { get; init; }
        public int? KeyPosition { get; init; }
        public bool IsMemoryOptimized { get; init; }
        // The table's enabled triggers, and those of them that run instead of a statement.
        public int Triggers { get; init; }
        public int InsteadOfTriggers { get; init; }
    }

    // A column of the table being edited. Pure: made from its catalog row, so the rules have unit tests.
    internal sealed class SqlServerEditColumn
    {
        internal SqlServerEditColumn(SqlServerEditColumnRow row)
        {
            Name = row.Name!;
            BaseType = row.BaseTypeName ?? "";
            Kind = row.IsEncrypted ? SqlServerEditKind.Encrypted : KindOf(row.BaseTypeName);
            Type = SqlServerTableScript.TypeText(new SqlServerColumnInfo
            {
                TypeName = BaseType, MaxLength = row.MaxLength, Precision = row.Precision, Scale = row.Scale
            });
            MaxBytes = row.MaxLength;
            Precision = row.Precision;
            Scale = row.Scale;
            Collation = row.Collation;
            // text and image keep them always; the catalog has 0 for them all the same.
            KeepsTrailingBlanks = row.IsAnsiPadded || BaseType is "text" or "image";
            HasXmlSchema = row.HasXmlSchema;
            IsMasked = row.IsMasked;
            Column = new EditableColumn
            {
                Name = Name,
                DataTypeName = row.TypeText,
                Category = CategoryOf(Kind, BaseType),
                IsNullable = row.IsNullable,
                KeyPosition = row.KeyPosition,
                HasDefault = row.HasDefault || row.IsIdentity || row.IsComputed || BaseType == "timestamp",
                ReadOnly = ReadOnlyOf(row, Kind)
            };
        }

        internal string Name { get; }
        internal SqlServerEditKind Kind { get; }
        // The built-in type's name (timestamp for rowversion), and as a conversion writes it (decimal(10,2)).
        internal string BaseType { get; }
        internal string Type { get; }
        // In bytes; -1 for max. Of no meaning for text and ntext.
        internal int MaxBytes { get; }
        internal int Precision { get; }
        internal int Scale { get; }
        internal string? Collation { get; }
        // False for a column made with ANSI_PADDING OFF: SQL Server cuts the blanks at a value's end (of bytes: the zeros).
        internal bool KeepsTrailingBlanks { get; }
        // SQL Server then writes the values as the schema's types have them (007.50 as 7.5), and adds its defaults.
        internal bool HasXmlSchema { get; }
        internal bool IsMasked { get; }
        internal EditableColumn Column { get; }

        internal string Quoted => SqlServerIdentifier.Quote(Name);

        // Why a row can't be found by this key column; null when it can. A masked key is the dangerous one: the login sees
        // the same made-up value (0, xxxx) in many rows, and a real row may have it.
        internal string? KeyProblem
            => IsMasked ? "is masked for this login"
                : Kind is SqlServerEditKind.Encrypted ? "is encrypted"
                : Kind is SqlServerEditKind.Variant or SqlServerEditKind.ClrBytes or SqlServerEditKind.Other
                    ? $"has the type {Column.DataTypeName}, whose values can't be compared here"
                : null;

        // A type that isn't listed is read-only: what it makes of a text isn't known.
        internal static SqlServerEditKind KindOf(string? baseType) => baseType switch
        {
            "tinyint" or "smallint" or "int" or "bigint" => SqlServerEditKind.Integer,
            "decimal" or "numeric" => SqlServerEditKind.Decimal,
            "money" or "smallmoney" => SqlServerEditKind.Money,
            "float" => SqlServerEditKind.Float,
            "real" => SqlServerEditKind.Real,
            "bit" => SqlServerEditKind.Bit,
            "date" => SqlServerEditKind.Date,
            "time" => SqlServerEditKind.Time,
            "datetime" => SqlServerEditKind.DateTime,
            "smalldatetime" => SqlServerEditKind.SmallDateTime,
            "datetime2" => SqlServerEditKind.DateTime2,
            "datetimeoffset" => SqlServerEditKind.DateTimeOffset,
            "uniqueidentifier" => SqlServerEditKind.Guid,
            "nchar" or "nvarchar" or "ntext" => SqlServerEditKind.UnicodeText,
            "char" or "varchar" or "text" => SqlServerEditKind.AnsiText,
            "xml" => SqlServerEditKind.Xml,
            "binary" or "varbinary" or "image" or "timestamp" => SqlServerEditKind.Bytes,
            "hierarchyid" => SqlServerEditKind.HierarchyId,
            null or "geometry" or "geography" => SqlServerEditKind.ClrBytes,
            "sql_variant" => SqlServerEditKind.Variant,
            _ => SqlServerEditKind.Other
        };

        private static ColumnReadOnlyReason? ReadOnlyOf(SqlServerEditColumnRow row, SqlServerEditKind kind)
            => row.IsComputed ? ColumnReadOnlyReason.Generated
                : row.IsIdentity ? ColumnReadOnlyReason.Identity
                : row.IsEncrypted || row.IsMasked ? ColumnReadOnlyReason.Hidden
                : kind is SqlServerEditKind.Bytes or SqlServerEditKind.HierarchyId or SqlServerEditKind.ClrBytes ? ColumnReadOnlyReason.Binary
                : kind is SqlServerEditKind.Variant or SqlServerEditKind.Other ? ColumnReadOnlyReason.Unsupported
                : null;

        // As the query results have them (SqlServerQueryRunner.CategoryOf).
        private static DbTypeCategory CategoryOf(SqlServerEditKind kind, string baseType) => kind switch
        {
            SqlServerEditKind.Integer or SqlServerEditKind.Decimal or SqlServerEditKind.Money or SqlServerEditKind.Float
                or SqlServerEditKind.Real => DbTypeCategory.Number,
            SqlServerEditKind.Bit => DbTypeCategory.Boolean,
            SqlServerEditKind.Date or SqlServerEditKind.Time or SqlServerEditKind.DateTime or SqlServerEditKind.SmallDateTime
                or SqlServerEditKind.DateTime2 or SqlServerEditKind.DateTimeOffset => DbTypeCategory.DateTime,
            SqlServerEditKind.UnicodeText or SqlServerEditKind.AnsiText or SqlServerEditKind.Xml => DbTypeCategory.Text,
            SqlServerEditKind.Bytes or SqlServerEditKind.HierarchyId or SqlServerEditKind.ClrBytes
                or SqlServerEditKind.Encrypted => DbTypeCategory.Binary,
            SqlServerEditKind.Other when baseType == "json" => DbTypeCategory.Json,
            _ => DbTypeCategory.Other
        };
    }
}

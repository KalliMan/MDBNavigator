using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.SqlServer
{
    // A table on its way to another database type, as SqlServerTransferReader's catalog query gives it. A record, so that the
    // definition before the rows can be compared with the one after them. Init properties, so Dapper fills them.
    internal sealed record SqlServerSourceTableRow
    {
        public string Schema { get; init; } = "";
        public string Name { get; init; } = "";
        public bool IsGraph { get; init; }
        public bool IsExternal { get; init; }
        public bool IsMemoryOptimized { get; init; }
        // System-versioned: the older versions of its rows are in another table.
        public bool HasHistory { get; init; }
        public bool HasDisabledKey { get; init; }
        // A row-level security policy that hides rows, as far as the login may see it.
        public bool HasRowFilter { get; init; }
        // The database's settings.
        public bool AllowsSnapshot { get; init; }
        public bool ReadsCommittedSnapshot { get; init; }
        // The catalog's count, close but not exact.
        public long Rows { get; init; }

        // One statement sees one moment's rows by itself with read committed snapshot, and in a memory-optimized table.
        internal bool IsOnePicture => AllowsSnapshot || ReadsCommittedSnapshot || IsMemoryOptimized;
        // At SNAPSHOT a memory-optimized table is refused (41332).
        internal bool TakesSnapshot => AllowsSnapshot && !IsMemoryOptimized;
    }

    internal sealed record SqlServerSourceColumnRow
    {
        public string Name { get; init; } = "";
        // null for a CLR type that the login may not see.
        public string? TypeName { get; init; }
        // The built-in type under an alias type and sysname, else TypeName; null for a user's own CLR type.
        public string? BaseTypeName { get; init; }
        // In bytes, two for each character of nchar and nvarchar; -1 for max. Without a meaning for text, ntext and image.
        public short MaxLength { get; init; }
        public byte Precision { get; init; }
        public byte Scale { get; init; }
        // Of the collation, which nchar and nvarchar have too; null for anything but text.
        public int? CodePage { get; init; }
        public bool IsNullable { get; init; }
        public bool IsComputed { get; init; }
        public bool IsColumnSet { get; init; }
        public bool IsEncrypted { get; init; }
        public bool IsMasked { get; init; }
        // The login sees made-up values here (SqlServerMasking).
        public bool IsMaskedForLogin { get; init; }
        public bool CanRead { get; init; }
        public int? KeyPosition { get; init; }
        public bool IsIdentity { get; init; }
        // The step of the identity, or of the sequence whose next number is the default; null without one.
        public string? Increment { get; init; }

        internal SqlServerEditKind Kind => SqlServerEditColumn.KindOf(BaseTypeName);
    }

    // What SQL Server's columns are in shared types (docs/specs/copy-across-types.md, "What each source type becomes"). Pure, so
    // it is tested without a database.
    internal static class SqlServerSourceColumns
    {
        // What hierarchyid's ToString() gives at most: an nvarchar(4000). With a length its column can be a key on some servers.
        private const int MaxHierarchyLength = 4000;

        private const string HalfACharacter = "a text has half of a character (a surrogate without its pair)";
        private const string BadBytes = "a text has bytes that are no character of its code page";

        // columns: those of the result's Columns, each with its row.
        internal static SharedTable Table(SqlServerSourceTableRow table, IReadOnlyList<SqlServerSourceColumnRow> rows,
            out IReadOnlyDictionary<SharedColumn, SqlServerSourceColumnRow> columns)
        {
            var read = rows.Where(row => LeftOutReason(row) is null).Select(row => (Column: Column(row), Row: row)).ToList();
            columns = read.ToDictionary(pair => pair.Column, pair => pair.Row);
            return new SharedTable
            {
                Schema = table.Schema,
                Name = table.Name,
                Columns = read.Select(pair => pair.Column).ToList(),
                LeftOut = rows.Where(row => LeftOutReason(row) is not null)
                    .Select(row => new LeftOutColumn(row.Name, SourceTypeOf(row), LeftOutReason(row)!, row.KeyPosition is not null)).ToList(),
                EstimatedRows = table.Rows > 0 ? table.Rows : null,
                Remarks = Remarks(table, rows).ToList()
            };
        }

        private static IEnumerable<TransferRemark> Remarks(SqlServerSourceTableRow table, IReadOnlyList<SqlServerSourceColumnRow> rows)
        {
            // Besides the reason at each column: this one is the copy's error.
            if (rows.Count > 0 && !rows.Any(row => row.CanRead))
            {
                yield return new(TransferRemarkWeight.Blocks, "You aren't allowed to read this table.");
            }
            if (table.IsGraph)
            {
                yield return new(TransferRemarkWeight.Blocks, "This is a graph table. Its nodes and edges belong to their own database, so it can't be copied.");
            }
            if (table.IsExternal)
            {
                yield return new(TransferRemarkWeight.Blocks, "This is an external table. Its rows are in another place, so it can't be copied from here.");
            }
            if (table.HasRowFilter)
            {
                yield return new(TransferRemarkWeight.Loss, "Row-level security is on for this table, so only the rows that you may see are copied.");
            }
            if (!table.IsOnePicture)
            {
                yield return new(TransferRemarkWeight.Loss, "The source database doesn't allow snapshot isolation, so rows that someone changes during the copy may be missing, doubled or half old.");
            }
            if (table.HasHistory)
            {
                yield return new(TransferRemarkWeight.Loss, "Only the table's current rows are copied, not their history.");
            }
            if (table.HasDisabledKey)
            {
                // It may have let duplicates in.
                yield return new(TransferRemarkWeight.Loss, "The primary key isn't copied, because it is disabled in the source.");
            }
        }

        // Why a column isn't copied; null when it is.
        private static string? LeftOutReason(SqlServerSourceColumnRow row)
            => !row.CanRead ? "you aren't allowed to read it"
                : row.IsEncrypted ? "it is encrypted (Always Encrypted), and the app doesn't have its key"
                : row.IsColumnSet ? "it is a column set, which only shows the sparse columns together"
                : row.IsMaskedForLogin ? (row.IsComputed ? "it is computed, and you see columns of this table only masked" : "you see it only masked")
                    + " (you don't have the UNMASK permission)"
                : row.BaseTypeName is null ? "the app can't read the values of a CLR type of the database's own"
                : TypeOf(row) is null ? "the app doesn't know its type"
                : null;

        private static SharedColumn Column(SqlServerSourceColumnRow row)
        {
            var type = TypeOf(row)!;
            var isNumbered = type.Kind is SharedTypeKind.Int16 or SharedTypeKind.Int32 or SharedTypeKind.Int64 && row.Increment is not null;
            var remarks = new List<TransferRemark>();
            if (row.BaseTypeName is "char" or "nchar")
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Fact, "The blanks that fill up a char are left out."));
            }
            if (row.BaseTypeName is "geometry" or "geography")
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Loss, "The number of the coordinate system (SRID) isn't in the text."));
            }
            if (row.Kind == SqlServerEditKind.Variant)
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Loss, "The type that each value has isn't copied."));
            }
            if (row.IsMasked)
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Loss, "Its mask isn't copied: who may read the copy sees the real values."));
            }
            if (isNumbered && row.Increment != "1")
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Loss, $"The source numbers this column in steps of {row.Increment}, which isn't copied."));
            }
            // An identity can be a decimal without decimal places. The other servers number only their whole numbers.
            if (row.IsIdentity && !isNumbered)
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Loss, $"The source numbers this column, which isn't copied for {row.BaseTypeName}."));
            }
            return new SharedColumn
            {
                Name = row.Name,
                Type = type,
                SourceType = SourceTypeOf(row),
                IsNullable = row.IsNullable,
                KeyPosition = row.KeyPosition,
                IsNumbered = isNumbered,
                IsAsText = IsAsText(row),
                StopsIf = StopsIf(row),
                Remarks = remarks
            };
        }

        // An alias type's name says nothing of what is in it. Without its schema, as the tree shows it.
        private static string SourceTypeOf(SqlServerSourceColumnRow row)
        {
            var type = row.BaseTypeName is null ? row.TypeName ?? "unknown type" : SqlServerTableScript.TypeText(new SqlServerColumnInfo
            {
                TypeName = row.BaseTypeName, MaxLength = row.MaxLength, Precision = row.Precision, Scale = row.Scale
            });
            return row.BaseTypeName is null || row.TypeName is null || row.TypeName == row.BaseTypeName ? type : $"{row.TypeName} ({type})";
        }

        // json and vector are SQL Server 2025's: by their names, not tried (the tests run on 2022).
        private static bool IsAsText(SqlServerSourceColumnRow row)
            => row.Kind is SqlServerEditKind.Xml or SqlServerEditKind.HierarchyId or SqlServerEditKind.ClrBytes or SqlServerEditKind.Variant || row.BaseTypeName == "vector";

        // Null: a type that came after this was written.
        private static SharedType? TypeOf(SqlServerSourceColumnRow row) => row.Kind switch
        {
            SqlServerEditKind.Bit => SharedType.Boolean,
            SqlServerEditKind.Integer => row.BaseTypeName switch
            {
                "tinyint" or "smallint" => SharedType.Int16,
                "int" => SharedType.Int32,
                _ => SharedType.Int64
            },
            SqlServerEditKind.Decimal => SharedType.Decimal(row.Precision, row.Scale),
            SqlServerEditKind.Money => SharedType.Decimal(row.BaseTypeName == "money" ? 19 : 10, 4),
            SqlServerEditKind.Real => SharedType.Float32,
            SqlServerEditKind.Float => SharedType.Float64,
            // n is a number of UTF-16 units or of bytes. A character has one or more of them, so there are at most n.
            SqlServerEditKind.UnicodeText => SharedType.Text(row.BaseTypeName == "ntext" || row.MaxLength < 0 ? null : row.MaxLength / 2),
            SqlServerEditKind.AnsiText => SharedType.Text(row.BaseTypeName == "text" || row.MaxLength < 0 ? null : row.MaxLength),
            SqlServerEditKind.Bytes => SharedType.Binary(row.BaseTypeName == "image" || row.MaxLength < 0 ? null : row.MaxLength),
            SqlServerEditKind.Date => SharedType.Date,
            SqlServerEditKind.Time => SharedType.Time(row.Scale),
            SqlServerEditKind.DateTime2 => SharedType.DateTime(row.Scale),
            // Steps of 1/300 of a second, which SQL Server itself writes as .000, .003 and .007.
            SqlServerEditKind.DateTime => SharedType.DateTime(3),
            SqlServerEditKind.SmallDateTime => SharedType.DateTime(0),
            SqlServerEditKind.DateTimeOffset => SharedType.Instant(row.Scale),
            SqlServerEditKind.Guid => SharedType.Uuid,
            SqlServerEditKind.HierarchyId => SharedType.Text(MaxHierarchyLength),
            SqlServerEditKind.Xml or SqlServerEditKind.Variant or SqlServerEditKind.ClrBytes => SharedType.Text(),
            _ when row.BaseTypeName == "json" => SharedType.Json,
            _ when row.BaseTypeName == "vector" => SharedType.Text(),
            _ => null
        };

        // SQL Server's values that the shared type can't say. Tried: the code pages of one byte have a character for every byte, and
        // no date, time or number of SQL Server is outside its shared type.
        private static string? StopsIf(SqlServerSourceColumnRow row) => row.Kind switch
        {
            SqlServerEditKind.UnicodeText => HalfACharacter,
            SqlServerEditKind.AnsiText when row.CodePage is 932 or 936 or 949 or 950 or 65001 => BadBytes,
            SqlServerEditKind.Variant => $"{HalfACharacter} or bytes that are no character of its code page",
            _ => null
        };
    }
}

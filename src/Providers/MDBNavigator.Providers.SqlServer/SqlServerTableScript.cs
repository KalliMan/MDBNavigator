using System.Globalization;
using System.Text;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    // A table as SqlServerScriptGenerator reads it from the catalog. Classes with init properties, so Dapper fills them by
    // name. An expression (a default, a check, a computed column, an index filter) is null when the login may not see it:
    // SQL Server shows the object's name to a login without the VIEW DEFINITION permission, and NULL for its text.
    internal sealed class SqlServerTableInfo
    {
        public string Schema { get; init; } = "";
        public string Name { get; init; } = "";
        public bool IsNode { get; init; }
        public bool IsEdge { get; init; }
        // The login lacks VIEW DEFINITION on the table. The catalog then also hides security policies and other people's
        // permissions, without a trace, so the script says it may be missing things.
        public bool IsDefinitionHidden { get; init; }
        public bool IsMemoryOptimized { get; init; }
        // A row-level security policy, as far as the login may see it, hides rows from some logins.
        public bool HasRowFilter { get; init; }
    }

    internal sealed class SqlServerColumnInfo
    {
        public string Name { get; init; } = "";
        public string TypeName { get; init; } = "";
        public string TypeSchema { get; init; } = "";
        public bool IsUserDefinedType { get; init; }
        // The login may not see the user-defined type. TypeName is then its base type, or empty for a CLR type, which has none.
        public bool IsTypeHidden { get; init; }
        public bool IsRowVersion { get; init; }
        // In bytes, two for each character of nchar and nvarchar; -1 for max.
        public short MaxLength { get; init; }
        public byte Precision { get; init; }
        public byte Scale { get; init; }
        public string? XmlCollectionSchema { get; init; }
        public string? XmlCollection { get; init; }
        public bool IsXmlDocument { get; init; }
        // The column has an XML schema collection, but the login may not see it: XmlCollection is null.
        public bool IsXmlCollectionHidden { get; init; }
        // Only when it differs from the database's.
        public string? Collation { get; init; }
        public bool IsNullable { get; init; }
        public bool IsRowGuidCol { get; init; }
        public bool IsSparse { get; init; }
        public bool IsColumnSet { get; init; }
        public string? MaskingFunction { get; init; }
        // Filled by SQL Server: a system-versioned table's period columns, a ledger table's transaction columns.
        public bool IsGeneratedAlways { get; init; }
        // One of the columns SQL Server adds to a graph table ($node_id, $edge_id, $from_id, $to_id and what they stand on).
        public bool IsGraphColumn { get; init; }
        public bool IsIdentity { get; init; }
        public string? IdentitySeed { get; init; }
        public string? IdentityIncrement { get; init; }
        public bool IsIdentityNotForReplication { get; init; }
        public bool IsComputed { get; init; }
        public string? ComputedDefinition { get; init; }
        public bool IsPersisted { get; init; }
        public bool HasDefault { get; init; }
        public string? DefaultName { get; init; }
        public bool IsDefaultSystemNamed { get; init; }
        public string? DefaultDefinition { get; init; }

        // For copying a table (SqlServerTableCopySql), not for the script.
        // The built-in type under an alias type and sysname, else TypeName; null for a CLR type that isn't SQL Server's own.
        public string? BaseTypeName { get; init; }
        // Of a text column, also when it is the database's.
        public string? ColumnCollation { get; init; }
        public int? CodePage { get; init; }
        // False: made with ANSI_PADDING OFF, so SQL Server cuts the blanks (or zero bytes) at a value's end.
        public bool IsAnsiPadded { get; init; } = true;
        public bool IsEncrypted { get; init; }
        public bool IsMasked { get; init; }
        // The login sees made-up values here: the column is masked, or computed from masked ones (SqlServerMasking).
        public bool IsMaskedForLogin { get; init; }
    }

    internal sealed class SqlServerIndexInfo
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        // sys.indexes.type: 1 clustered, 2 nonclustered, 5 clustered columnstore, 6 nonclustered columnstore, 7 hash (of a
        // memory-optimized table). The other types never get here (SqlServerScriptGenerator's IndexesSql).
        public byte Type { get; init; }
        public bool IsUnique { get; init; }
        public bool IsPrimaryKey { get; init; }
        public bool IsUniqueConstraint { get; init; }
        public bool IsSystemNamed { get; init; }
        public bool HasFilter { get; init; }
        public string? Filter { get; init; }
        public bool IgnoreDupKey { get; init; }
        public byte FillFactor { get; init; }
        public bool IsPadded { get; init; }
        public bool AllowRowLocks { get; init; } = true;
        public bool AllowPageLocks { get; init; } = true;
        public bool OptimizeForSequentialKey { get; init; }
        public bool NoRecompute { get; init; }
        public int? CompressionDelay { get; init; }
        public bool IsDisabled { get; init; }

        internal bool IsConstraint => IsPrimaryKey || IsUniqueConstraint;
        internal bool IsClustered => Type is 1 or 5;
        internal bool IsColumnstore => Type is 5 or 6;
    }

    internal sealed class SqlServerIndexColumnInfo
    {
        public int IndexId { get; init; }
        public string Name { get; init; } = "";
        // Its place in the key, from 1; 0 for a column that isn't in the key.
        public byte KeyOrdinal { get; init; }
        public bool IsDescending { get; init; }
        public bool IsIncluded { get; init; }
        // Its place in a columnstore index's ORDER, from 1; 0 for none.
        public byte OrderOrdinal { get; init; }
    }

    internal sealed class SqlServerCheckInfo
    {
        public string Name { get; init; } = "";
        public bool IsSystemNamed { get; init; }
        public bool IsNotForReplication { get; init; }
        public bool IsDisabled { get; init; }
        public string? Definition { get; init; }
    }

    internal sealed class SqlServerForeignKeyInfo
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public bool IsSystemNamed { get; init; }
        public bool IsNotForReplication { get; init; }
        public bool IsDisabled { get; init; }
        // null when the login may not see the table it points to.
        public string? ReferencedSchema { get; init; }
        public string? ReferencedTable { get; init; }
        // sys.foreign_keys' words: NO_ACTION, CASCADE, SET_NULL, SET_DEFAULT.
        public string OnDelete { get; init; } = "NO_ACTION";
        public string OnUpdate { get; init; } = "NO_ACTION";
    }

    internal sealed class SqlServerForeignKeyColumnInfo
    {
        public int ForeignKeyId { get; init; }
        public string Name { get; init; } = "";
        public string? ReferencedName { get; init; }
    }

    // Something the table has that its script leaves out (SqlServerScriptGenerator's LeftOutSql). Name: which one, or null.
    internal sealed class SqlServerLeftOutInfo
    {
        public string What { get; init; } = "";
        public string? Name { get; init; }
    }

    // An enabled trigger that runs for inserted rows.
    internal sealed class SqlServerInsertTriggerInfo
    {
        public string Name { get; init; } = "";
        public bool IsInsteadOf { get; init; }
    }

    internal sealed class SqlServerTableParts
    {
        public SqlServerTableInfo Table { get; init; } = new();
        public IReadOnlyList<SqlServerColumnInfo> Columns { get; init; } = [];
        public IReadOnlyList<SqlServerIndexInfo> Indexes { get; init; } = [];
        public IReadOnlyList<SqlServerIndexColumnInfo> IndexColumns { get; init; } = [];
        public IReadOnlyList<SqlServerCheckInfo> Checks { get; init; } = [];
        public IReadOnlyList<SqlServerForeignKeyInfo> ForeignKeys { get; init; } = [];
        public IReadOnlyList<SqlServerForeignKeyColumnInfo> ForeignKeyColumns { get; init; } = [];
        public IReadOnlyList<SqlServerLeftOutInfo> LeftOut { get; init; } = [];
        public IReadOnlyList<SqlServerInsertTriggerInfo> InsertTriggers { get; init; } = [];
    }

    // Writes a table's CREATE and INSERT scripts from its catalog rows. Pure, so every rule has a unit test.
    internal static class SqlServerTableScript
    {
        // Between the parts of a script that the app, SSMS and sqlcmd run as batches of their own.
        internal const string BatchSeparator = "\nGO\n\n";

        // The table with its defaults, primary key, unique and check constraints; then, each in a batch of its own, the
        // other indexes and the foreign keys. A foreign key needs the table it points to, so it comes last: when that table
        // is missing, the script stops there (a failed batch stops a script) and the table itself is complete.
        // A constraint SQL Server named itself (PK__orders__3213E83F...) gets no name: the name is unique in a schema, so
        // the script would fail next to the original, and the new table gets a name of its own anyway.
        // Constraints and indexes are switched off last of all: with the clustered index disabled no other index can be made
        // (error 1987), and with a key disabled no foreign key to it (1776).
        // The main things the table has and the script can't make are named in a comment at the top, and so is everything the
        // login may not see, with what can't be made without it.
        internal static string Create(SqlServerTableParts parts)
        {
            var table = Qualified(parts.Table.Schema, parts.Table.Name);
            var hidden = new List<string>();
            var withoutColumns = LeftOutColumns(parts.Columns, hidden);

            var lines = new List<string>();
            foreach (var column in parts.Columns.Where(c => !c.IsGraphColumn && !withoutColumns.Contains(c.Name)))
            {
                if (column.IsTypeHidden && !column.IsComputed)
                {
                    hidden.Add($"the type of {Quote(column.Name)} (its base type is used)");
                }
                if (column.IsXmlCollectionHidden)
                {
                    hidden.Add($"the XML schema collection of {Quote(column.Name)}");
                }
                if (column.HasDefault && column.DefaultDefinition is null)
                {
                    hidden.Add($"the default of {Quote(column.Name)}");
                }
                lines.Add(Column(column));
            }

            var columnCount = lines.Count;
            var indexes = new List<SqlServerIndexInfo>();
            foreach (var index in parts.Indexes)
            {
                var missing = NamedColumns(index, parts.IndexColumns).FirstOrDefault(withoutColumns.Contains);
                if (missing is null && (!index.HasFilter || index.Filter is not null))
                {
                    indexes.Add(index);
                    continue;
                }
                // Without its filter it would be another index.
                var kind = index.IsPrimaryKey ? "primary key" : index.IsUniqueConstraint ? "unique constraint" : "index";
                hidden.Add($"{kind} {Quote(index.Name)}{Uses(missing)}");
            }
            lines.AddRange(indexes.Where(i => i.IsConstraint).OrderByDescending(i => i.IsPrimaryKey).Select(i => KeyConstraint(i, parts.IndexColumns)));

            var disabledConstraints = new List<string>();
            foreach (var check in parts.Checks)
            {
                var missing = Mentioned(check.Definition, withoutColumns);
                if (check.Definition is null || missing is not null)
                {
                    hidden.Add($"check constraint {Quote(check.Name)}{Uses(missing)}");
                    continue;
                }
                if (check.IsDisabled)
                {
                    disabledConstraints.Add(check.Name);
                }
                lines.Add($"{ConstraintName(check.Name, check.IsSystemNamed && !check.IsDisabled)}CHECK {NotForReplication(check.IsNotForReplication)}{check.Definition}");
            }

            var create = new StringBuilder($"CREATE TABLE {table}");
            if (lines.Count > 0)
            {
                create.Append("\n(\n    ").AppendJoin(",\n    ", lines).Append("\n)");
            }
            // A graph table's own columns ($node_id, $edge_id, $from_id, $to_id) come with these words.
            create.Append(parts.Table.IsNode ? " AS NODE" : parts.Table.IsEdge ? " AS EDGE" : "").Append(';');

            var foreignKeys = new List<string>();
            foreach (var key in parts.ForeignKeys)
            {
                var columns = parts.ForeignKeyColumns.Where(c => c.ForeignKeyId == key.Id).ToList();
                // A foreign key to its own table needs the columns at both ends.
                var pointsToItself = key.ReferencedSchema == parts.Table.Schema && key.ReferencedTable == parts.Table.Name;
                var missing = columns.Select(c => c.Name).FirstOrDefault(withoutColumns.Contains)
                    ?? (pointsToItself ? columns.Select(c => c.ReferencedName).FirstOrDefault(name => name is not null && withoutColumns.Contains(name)) : null);
                if (missing is not null || key.ReferencedSchema is null || key.ReferencedTable is null || columns.Any(c => c.ReferencedName is null))
                {
                    hidden.Add($"foreign key {Quote(key.Name)}{Uses(missing)}");
                    continue;
                }
                if (key.IsDisabled)
                {
                    disabledConstraints.Add(key.Name);
                }
                foreignKeys.Add($"ALTER TABLE {table} ADD {ConstraintName(key.Name, key.IsSystemNamed && !key.IsDisabled)}"
                    + $"FOREIGN KEY ({string.Join(", ", columns.Select(c => Quote(c.Name)))})"
                    + $" REFERENCES {Qualified(key.ReferencedSchema, key.ReferencedTable)} ({string.Join(", ", columns.Select(c => Quote(c.ReferencedName!)))})"
                    + Action(" ON DELETE ", key.OnDelete) + Action(" ON UPDATE ", key.OnUpdate)
                    + (key.IsNotForReplication ? " NOT FOR REPLICATION" : "") + ";");
            }

            // Switched off as in the original. Only a named constraint can be, which is why a disabled one keeps its name.
            var disabled = disabledConstraints.Select(name => $"ALTER TABLE {table} NOCHECK CONSTRAINT {Quote(name)};")
                .Concat(DisabledIndexes(table, indexes));

            // Nothing is left to make: every column was left out (what the login may not see). CREATE TABLE with no column is
            // not SQL, so the comments are the whole script. A graph table has columns of its own.
            if (columnCount == 0 && !parts.Table.IsNode && !parts.Table.IsEdge)
            {
                return Comment(parts.LeftOut, hidden, parts.Table.IsDefinitionHidden).TrimEnd('\n');
            }

            var batches = new[] { create.ToString(), string.Join("\n", Indexes(table, indexes, parts.IndexColumns)), string.Join("\n", foreignKeys), string.Join("\n", disabled) }
                .Where(batch => batch.Length > 0);
            return Comment(parts.LeftOut, hidden, parts.Table.IsDefinitionHidden) + string.Join(BatchSeparator, batches);
        }

        // The columns SQL Server fills itself are left out. With no other column, DEFAULT VALUES is the whole insert.
        internal static string Insert(SqlServerTableParts parts)
        {
            var table = Qualified(parts.Table.Schema, parts.Table.Name);
            var columns = parts.Columns
                .Where(c => !c.IsGraphColumn && !c.IsIdentity && !c.IsComputed && !c.IsRowVersion && !c.IsGeneratedAlways && !c.IsColumnSet)
                .Select(c => Quote(c.Name))
                .ToList();
            if (parts.Table.IsEdge)
            {
                // The rows the edge joins: without them SQL Server takes no edge.
                columns.InsertRange(0, ["$from_id", "$to_id"]);
            }
            return columns.Count == 0
                ? $"INSERT INTO {table} DEFAULT VALUES;"
                : $"INSERT INTO {table} ({string.Join(", ", columns)})\nVALUES ({string.Join(", ", columns.Select(_ => "DEFAULT"))});";
        }

        // The indexes that aren't constraints, one statement each, in index order: the clustered one first. Also an indexed
        // view's.
        internal static IEnumerable<string> Indexes(string on, IEnumerable<SqlServerIndexInfo> indexes, IReadOnlyList<SqlServerIndexColumnInfo> indexColumns)
            => indexes.Where(index => !index.IsConstraint).Select(index => Index(on, index, indexColumns) + ";");

        // For after every index and foreign key (see Create).
        internal static IEnumerable<string> DisabledIndexes(string on, IEnumerable<SqlServerIndexInfo> indexes)
            => indexes.Where(index => index.IsDisabled).Select(index => $"ALTER INDEX {Quote(index.Name)} ON {on} DISABLE;");

        // The columns that can't be written: one of a CLR type the login may not see, and a computed one whose expression it
        // may not see or that uses such a column (a computed column can't use another computed one).
        private static HashSet<string> LeftOutColumns(IReadOnlyList<SqlServerColumnInfo> columns, List<string> hidden)
        {
            var leftOut = new HashSet<string>(StringComparer.Ordinal);
            foreach (var column in columns.Where(c => !c.IsComputed && c.IsTypeHidden && c.TypeName.Length == 0))
            {
                hidden.Add($"column {Quote(column.Name)} and its type");
                leftOut.Add(column.Name);
            }
            foreach (var column in columns.Where(c => c.IsComputed))
            {
                var missing = Mentioned(column.ComputedDefinition, leftOut);
                if (column.ComputedDefinition is null || missing is not null)
                {
                    hidden.Add($"computed column {Quote(column.Name)}{Uses(missing)}");
                    leftOut.Add(column.Name);
                }
            }
            return leftOut;
        }

        // The first of the columns that an expression uses, or null. The catalog writes every column in an expression as
        // [name]. The same text inside a string counts too: then something is left out, and named, that could have stayed.
        private static string? Mentioned(string? expression, IEnumerable<string> columns)
            => expression is null ? null : columns.FirstOrDefault(column => expression.Contains(Quote(column), StringComparison.OrdinalIgnoreCase));

        private static string Uses(string? column) => column is null ? "" : $" (it uses {Quote(column)})";

        // The columns an index's statement names: its key, the included ones and a columnstore's order. A clustered
        // columnstore index holds every column and names none, and a partitioning column is there with none of these marks.
        private static IEnumerable<string> NamedColumns(SqlServerIndexInfo index, IReadOnlyList<SqlServerIndexColumnInfo> indexColumns)
            => indexColumns
                .Where(c => c.IndexId == index.Id && (c.KeyOrdinal > 0 || c.OrderOrdinal > 0 || (c.IsIncluded && !(index.IsClustered && index.IsColumnstore))))
                .Select(c => c.Name);

        private static string Index(string on, SqlServerIndexInfo index, IReadOnlyList<SqlServerIndexColumnInfo> indexColumns)
        {
            var columns = indexColumns.Where(c => c.IndexId == index.Id).ToList();
            var included = columns.Where(c => c.IsIncluded).Select(c => Quote(c.Name)).ToList();
            var clustered = index.IsClustered ? "CLUSTERED" : "NONCLUSTERED";
            var sql = new StringBuilder();
            if (index.IsColumnstore)
            {
                // A clustered one holds every column, so it names none.
                var order = columns.Where(c => c.OrderOrdinal > 0).OrderBy(c => c.OrderOrdinal).Select(c => Quote(c.Name)).ToList();
                sql.Append($"CREATE {clustered} COLUMNSTORE INDEX {Quote(index.Name)} ON {on}")
                    .Append(index.IsClustered ? "" : $" ({string.Join(", ", included)})")
                    .Append(order.Count > 0 ? $" ORDER ({string.Join(", ", order)})" : "");
            }
            else
            {
                sql.Append($"CREATE {(index.IsUnique ? "UNIQUE " : "")}{clustered} INDEX {Quote(index.Name)} ON {on} {KeyColumns(index, indexColumns)}")
                    .Append(included.Count > 0 ? $" INCLUDE ({string.Join(", ", included)})" : "");
            }
            return sql.Append(index.HasFilter ? $" WHERE {index.Filter}" : "").Append(IndexOptions(index)).ToString();
        }

        private static string KeyConstraint(SqlServerIndexInfo index, IReadOnlyList<SqlServerIndexColumnInfo> indexColumns)
            => ConstraintName(index.Name, index.IsSystemNamed && !index.IsDisabled)
                + (index.IsPrimaryKey ? "PRIMARY KEY " : "UNIQUE ")
                + (index.IsClustered ? "CLUSTERED " : "NONCLUSTERED ")
                + KeyColumns(index, indexColumns)
                + IndexOptions(index);

        // Without a name and options: SQL Server names it, as a name must be unique in its schema.
        internal static string PrimaryKey(SqlServerIndexInfo index, IReadOnlyList<SqlServerIndexColumnInfo> indexColumns)
            => "PRIMARY KEY " + (index.IsClustered ? "CLUSTERED " : "NONCLUSTERED ") + KeyColumns(index, indexColumns);

        private static string KeyColumns(SqlServerIndexInfo index, IReadOnlyList<SqlServerIndexColumnInfo> indexColumns)
            => "(" + string.Join(", ", indexColumns
                .Where(c => c.IndexId == index.Id && c.KeyOrdinal > 0)
                .OrderBy(c => c.KeyOrdinal)
                .Select(c => Quote(c.Name) + (c.IsDescending ? " DESC" : ""))) + ")";

        // Only what differs from SQL Server's defaults.
        private static string IndexOptions(SqlServerIndexInfo index)
        {
            var options = new List<string>();
            if (index.IsColumnstore)
            {
                if (index.CompressionDelay is > 0)
                {
                    options.Add($"COMPRESSION_DELAY = {Number(index.CompressionDelay.Value)}");
                }
            }
            else
            {
                if (index.FillFactor > 0) options.Add($"FILLFACTOR = {Number(index.FillFactor)}");
                if (index.IsPadded) options.Add("PAD_INDEX = ON");
                if (index.IgnoreDupKey) options.Add("IGNORE_DUP_KEY = ON");
                if (index.NoRecompute) options.Add("STATISTICS_NORECOMPUTE = ON");
                if (!index.AllowRowLocks) options.Add("ALLOW_ROW_LOCKS = OFF");
                if (!index.AllowPageLocks) options.Add("ALLOW_PAGE_LOCKS = OFF");
                if (index.OptimizeForSequentialKey) options.Add("OPTIMIZE_FOR_SEQUENTIAL_KEY = ON");
            }
            return options.Count > 0 ? $" WITH ({string.Join(", ", options)})" : "";
        }

        internal static string Column(SqlServerColumnInfo column)
            => Column(column, TypeText(column), column.Collation, column.IsDefaultSystemNamed);

        // For a table in another schema or database (SqlServerTableCopySql): with another type or collation, and with a default
        // that SQL Server names.
        internal static string Column(SqlServerColumnInfo column, string typeText, string? collation)
            => Column(column, typeText, collation, isDefaultUnnamed: true);

        private static string Column(SqlServerColumnInfo column, string typeText, string? collation, bool isDefaultUnnamed)
        {
            if (column.IsComputed)
            {
                // SQL Server works the nullability out from the expression; only a persisted column may state it.
                return $"{Quote(column.Name)} AS {column.ComputedDefinition}"
                    + (column.IsPersisted ? " PERSISTED" + (column.IsNullable ? "" : " NOT NULL") : "");
            }
            var sql = new StringBuilder($"{Quote(column.Name)} {typeText}");
            if (column.IsColumnSet)
            {
                return sql.Append(" COLUMN_SET FOR ALL_SPARSE_COLUMNS").ToString();
            }
            if (collation is not null) sql.Append($" COLLATE {collation}");
            if (column.IsSparse) sql.Append(" SPARSE");
            // The catalog's text has its single quotes doubled already.
            if (column.MaskingFunction is not null) sql.Append($" MASKED WITH (FUNCTION = '{column.MaskingFunction}')");
            if (column.IsIdentity)
            {
                sql.Append($" IDENTITY({column.IdentitySeed},{column.IdentityIncrement})")
                    .Append(column.IsIdentityNotForReplication ? " NOT FOR REPLICATION" : "");
            }
            // Always said: what a column without it gets depends on the session and, for an alias type, on the type.
            sql.Append(column.IsNullable ? " NULL" : " NOT NULL");
            if (column.IsRowGuidCol) sql.Append(" ROWGUIDCOL");
            if (column.DefaultDefinition is not null)
            {
                sql.Append($" {ConstraintName(column.DefaultName!, isDefaultUnnamed)}DEFAULT {column.DefaultDefinition}");
            }
            return sql.ToString();
        }

        // The type as a column definition writes it. A type the user made (an alias type or a CLR type) is named with its
        // schema; its length and the like are part of it.
        internal static string TypeText(SqlServerColumnInfo column)
        {
            if (column.IsUserDefinedType)
            {
                return Qualified(column.TypeSchema, column.TypeName);
            }
            return column.TypeName switch
            {
                "char" or "varchar" or "binary" or "varbinary" => $"{column.TypeName}({Length(column.MaxLength)})",
                "nchar" or "nvarchar" => $"{column.TypeName}({Length(column.MaxLength == -1 ? -1 : column.MaxLength / 2)})",
                "decimal" or "numeric" => $"{column.TypeName}({Number(column.Precision)},{Number(column.Scale)})",
                "time" or "datetime2" or "datetimeoffset" => $"{column.TypeName}({Number(column.Scale)})",
                // The catalog's old name for the same type; CREATE TABLE's timestamp is deprecated.
                "timestamp" => "rowversion",
                "xml" when column.XmlCollection is not null
                    => $"xml({(column.IsXmlDocument ? "DOCUMENT" : "CONTENT")} {Qualified(column.XmlCollectionSchema!, column.XmlCollection)})",
                // SQL Server 2025: a header of 8 bytes, then 4 bytes for each dimension.
                "vector" => $"vector({Number((column.MaxLength - 8) / 4)})",
                _ => column.TypeName
            };
        }

        private static string Length(int length) => length == -1 ? "max" : Number(length);

        private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

        private static string ConstraintName(string name, bool isSystemNamed) => isSystemNamed ? "" : $"CONSTRAINT {Quote(name)} ";

        private static string NotForReplication(bool notForReplication) => notForReplication ? "NOT FOR REPLICATION " : "";

        private static string Action(string on, string action) => action == "NO_ACTION" ? "" : on + action.Replace('_', ' ');

        // "triggers [a], [b]; permissions"
        internal static string Names(IEnumerable<SqlServerLeftOutInfo> leftOut)
            => string.Join("; ", leftOut.GroupBy(item => item.What).Select(group =>
            {
                var names = group.Where(item => item.Name is not null).Select(item => Quote(item.Name!)).ToList();
                return names.Count > 0 ? $"{group.Key} {string.Join(", ", names)}" : group.Key;
            }));

        private const string MaySeeLess = "This login may not see everything the table has, for example security policies and permissions.";

        private static string Comment(IEnumerable<SqlServerLeftOutInfo> leftOut, List<string> hidden, bool isDefinitionHidden)
        {
            var comment = new StringBuilder();
            var names = Names(leftOut);
            if (names.Length > 0)
            {
                comment.Append("-- The table has more than this script makes: ").Append(InComment(names)).Append(".\n");
            }
            if (hidden.Count > 0 || isDefinitionHidden)
            {
                // One comment: what is known to be left out, then what may be (it is not in the catalog for this login).
                comment.Append("-- ")
                    .Append(hidden.Count > 0 ? "Left out, because showing it needs the VIEW DEFINITION permission: " + InComment(string.Join("; ", hidden)) + "." : "")
                    .Append(hidden.Count > 0 && isDefinitionHidden ? " " : "")
                    .Append(isDefinitionHidden ? MaySeeLess : "")
                    .Append('\n');
            }
            return comment.ToString();
        }
    }
}

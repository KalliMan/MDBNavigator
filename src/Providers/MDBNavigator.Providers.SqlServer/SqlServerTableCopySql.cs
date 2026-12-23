using Microsoft.Data.SqlClient;
using System.Data.SqlTypes;
using System.Globalization;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    // What one table copy does with the columns, worked out from the two catalogs before anything is written. Writes is in
    // the order of the SELECT (after its check column, see SqlServerTableCopySql.Select).
    internal sealed class SqlServerCopyPlan
    {
        // CREATE TABLE; null when the rows go into an existing table.
        public string? CreateTable { get; init; }
        // ALTER TABLE ... ADD PRIMARY KEY, after the rows; null when there is none to add.
        public string? AddPrimaryKey { get; init; }
        // The source's SELECT; empty with a Problem.
        public string Select { get; init; } = "";
        public IReadOnlyList<SqlServerCopyWrite> Writes { get; init; } = [];
        // Whether an identity column gets the source's numbers. That needs ALTER on an existing table, so it isn't asked for otherwise.
        public bool WritesIdentity { get; init; }
        // Source columns that are not copied because the target has none of that name.
        public IReadOnlyList<string> Skipped { get; init; } = [];
        // For the user, with a copy that succeeded: what is different in the target.
        public IReadOnlyList<string> Notes { get; init; } = [];
        // Why the copy can't be done as asked; null when it can.
        public string? Problem { get; init; }

        public static SqlServerCopyPlan Refused(string problem) => new() { Problem = problem };

        // Whether two plans write the same: the second one is made from the catalogs after the rows were copied.
        public bool IsSame(SqlServerCopyPlan other)
            => Problem == other.Problem && CreateTable == other.CreateTable && AddPrimaryKey == other.AddPrimaryKey && Select == other.Select
                && WritesIdentity == other.WritesIdentity && Writes.Select(w => w.Target).SequenceEqual(other.Writes.Select(w => w.Target)) && Notes.SequenceEqual(other.Notes);
    }

    // One column that is copied: the source's, and the target column's name, collation (text only) and built-in type.
    internal sealed record SqlServerCopyWrite(SqlServerColumnInfo Source, string Target, string? TargetCollation, string? TargetType);

    // An alias type or CLR type the target database has (SqlServerTableCopier.TypesSql).
    internal sealed class SqlServerUserType
    {
        public string Schema { get; init; } = "";
        public string Name { get; init; } = "";
        // The built-in type under an alias type; null for a CLR type.
        public string? BaseTypeName { get; init; }
        public short MaxLength { get; init; }
        public byte Precision { get; init; }
        public byte Scale { get; init; }
        public string? Collation { get; init; }
    }

    // The rules and the SQL text of Copy Table, from catalog values only. Pure, so every rule has a unit test.
    // Two rules decide most of it:
    // - A value arrives as it was or the copy fails. SqlBulkCopy itself isn't that strict: it rounds decimals, writes "?" for
    //   a character the code page lacks, replaces half a surrogate pair and drops blanks in XML, all without an error. So only
    //   the type pairs in Fits are allowed, and Select has the source check what depends on the value.
    // - What the new table doesn't have is said (Notes).
    internal static class SqlServerTableCopySql
    {
        // SQL Server's limit for a name.
        internal const int MaxNameLength = 128;

        // Select's check column makes the source fail with this text and the column's number in it ("Conversion failed when
        // converting the nvarchar value 'MDBNavigator column 3' to data type int.").
        internal const string CheckMarker = "MDBNavigator column ";
        // The same for a sql_variant column's other check (Checks).
        internal const string LongVariantMarker = "MDBNavigator variant ";

        private const int ConversionFailed = 245;
        // "Received an invalid column length from the bcp client for colid 2."
        private const int InvalidColumnLength = 4815;

        internal const string NoSnapshotNote =
            "The source database doesn't allow snapshot isolation, so rows that someone changed during the copy may be missing, doubled or half old. If nobody wrote to it, the copy is exact.";

        internal static string FewerRowsNote(long copied, long expected)
            => string.Create(CultureInfo.InvariantCulture, $"Copied {copied} of the {expected} rows that the source's catalog counts. If the table has a row-level security policy, the source login sees only some of them.");

        // Why a table can't have this name; null when it can. The validator has checked the length already.
        internal static string? NameProblem(string name)
            => name.Length > MaxNameLength ? $"The table name is longer than SQL Server's limit of {MaxNameLength} characters."
                // [dbo].[#name] is made in tempdb, whatever the schema says.
                : name.StartsWith('#') ? "A name that begins with # makes a temporary table, which would be gone right after the copy."
                : name.Contains('\0') ? "The table name has a character that SQL Server doesn't take in a name."
                : null;

        // ---- A new table ----

        internal static SqlServerCopyPlan Create(SqlServerTableParts source, string schema, string table, bool sameDatabase,
            IReadOnlyList<SqlServerUserType> targetTypes)
        {
            if (SourceProblem(source.Table, source.Columns) is { } problem)
            {
                return SqlServerCopyPlan.Refused(problem);
            }

            var notes = new List<string>();
            var hidden = new List<string>();
            var lines = new List<string>();
            var writes = new List<SqlServerCopyWrite>();
            var leftOut = new HashSet<string>(StringComparer.Ordinal);

            if (NotMade(source) is { Length: > 0 } notMade)
            {
                notes.Add($"The new table doesn't have these of the source's: {notMade}.");
            }

            foreach (var column in source.Columns)
            {
                var name = Quote(column.Name);
                if (column.IsColumnSet)
                {
                    notes.Add($"The column set {name} is not copied; the sparse columns it shows are.");
                    leftOut.Add(column.Name);
                    continue;
                }
                if (column.IsComputed)
                {
                    if (column.ComputedDefinition is null)
                    {
                        hidden.Add($"computed column {name}");
                        leftOut.Add(column.Name);
                        continue;
                    }
                    lines.Add(SqlServerTableScript.Column(column));
                    continue;
                }

                // As SQL Server has it, or the nearest thing the target database can have.
                var typeText = SqlServerTableScript.TypeText(column);
                var collation = column.ColumnCollation;
                if (column.IsUserDefinedType || column.IsTypeHidden)
                {
                    var same = targetTypes.FirstOrDefault(type => IsSame(type, column));
                    if (column.BaseTypeName is null && same is null)
                    {
                        return SqlServerCopyPlan.Refused(column.IsTypeHidden
                            ? $"Column {name} has a CLR type that the source login may not see."
                            : $"The target database has no type {Type(column)}, which column {name} needs. Create the type there first.");
                    }
                    if (column.BaseTypeName is not null && same is null)
                    {
                        typeText = BaseTypeText(column);
                        notes.Add(column.IsTypeHidden
                            ? $"Column {name} has the type {typeText}: the source login may not see the type it really has."
                            : $"Column {name} has the type {typeText}: the target database has no type {Type(column)} like the source's.");
                    }
                    else
                    {
                        // A COLLATE is refused for a user's type: it brings its own, and IsSame compared it.
                        collation = null;
                    }
                }
                if (column.XmlCollection is not null || column.IsXmlCollectionHidden)
                {
                    if (!sameDatabase || column.IsXmlCollectionHidden)
                    {
                        typeText = "xml";
                        notes.Add($"Column {name} is xml without its XML schema collection.");
                    }
                }

                if (column.HasDefault && column.DefaultDefinition is null)
                {
                    hidden.Add($"the default of {name}");
                }
                if (column.IsMasked && column.MaskingFunction is null)
                {
                    hidden.Add($"the mask of {name}");
                }
                lines.Add(SqlServerTableScript.Column(column, typeText, collation));

                if (column.IsRowVersion)
                {
                    notes.Add($"SQL Server gives the rowversion column {name} new values.");
                    continue;
                }
                writes.Add(new SqlServerCopyWrite(column, column.Name, collation ?? column.ColumnCollation, column.BaseTypeName));
            }

            string? addPrimaryKey = null;
            if (source.Indexes.FirstOrDefault(index => index.IsPrimaryKey) is { } key)
            {
                var missing = source.IndexColumns.Where(c => c.IndexId == key.Id && c.KeyOrdinal > 0).Select(c => c.Name).FirstOrDefault(leftOut.Contains);
                if (key.IsDisabled)
                {
                    // It may have let duplicates in.
                    notes.Add("The primary key is not copied: it is disabled in the source.");
                }
                else if (missing is not null)
                {
                    hidden.Add("the primary key");
                }
                else
                {
                    addPrimaryKey = $"ALTER TABLE {Qualified(schema, table)} ADD {SqlServerTableScript.PrimaryKey(key, source.IndexColumns)};";
                }
            }

            if (hidden.Count > 0)
            {
                notes.Add($"Not copied, because this login may not see how the source defines it: {string.Join(", ", hidden)}.");
            }
            AddValueNotes(notes, source, writes);

            return writes.Count == 0
                ? SqlServerCopyPlan.Refused("The table has no column whose values can be copied.")
                : new SqlServerCopyPlan
                {
                    CreateTable = $"CREATE TABLE {Qualified(schema, table)}\n(\n    {string.Join(",\n    ", lines)}\n);",
                    AddPrimaryKey = addPrimaryKey,
                    Select = Select(source.Table, writes),
                    Writes = writes,
                    WritesIdentity = writes.Any(w => w.Source.IsIdentity),
                    Notes = notes
                };
        }

        // ---- An existing table ----

        internal static SqlServerCopyPlan Append(SqlServerTableParts source, SqlServerTableParts target, bool sameDatabase)
        {
            if (target.Table.IsNode || target.Table.IsEdge)
            {
                return SqlServerCopyPlan.Refused("The target is a graph table. Rows can't be copied into graph tables.");
            }
            if (target.Columns.Any(c => c.IsColumnSet))
            {
                return SqlServerCopyPlan.Refused("The target has a column set, and SQL Server's bulk copy can't write into such a table.");
            }
            if (target.InsertTriggers.FirstOrDefault(t => t.IsInsteadOf) is { } insteadOf)
            {
                return SqlServerCopyPlan.Refused($"The target has the INSTEAD OF trigger {Quote(insteadOf.Name)}, which decides what is really written, so the copy couldn't be checked.");
            }

            var writes = new List<SqlServerCopyWrite>();
            var pairs = new List<(SqlServerColumnInfo Source, SqlServerColumnInfo Target)>();
            var skipped = new List<string>();
            var filled = new List<string>();
            // A column set only shows the sparse columns, which are copied themselves.
            foreach (var column in source.Columns.Where(c => !c.IsColumnSet))
            {
                if (Match(column.Name, source.Columns, target.Columns, c => c.Name, c => c.Name) is not { } match)
                {
                    skipped.Add(column.Name);
                }
                // Computed, rowversion and period columns are SQL Server's to fill.
                else if (match.IsComputed || match.IsRowVersion || match.IsGeneratedAlways)
                {
                    filled.Add(Quote(match.Name));
                }
                else
                {
                    pairs.Add((column, match));
                    writes.Add(new SqlServerCopyWrite(column, match.Name, match.ColumnCollation, match.BaseTypeName));
                }
            }
            if (SourceProblem(source.Table, pairs.Select(p => p.Source)) is { } problem)
            {
                return SqlServerCopyPlan.Refused(problem);
            }
            if (pairs.Count == 0)
            {
                return SqlServerCopyPlan.Refused("The two tables have no column names in common, so there is nothing to copy.");
            }

            var misfits = pairs.Where(p => !Fits(p.Source, p.Target, sameDatabase))
                .Select(p => $"{Quote(p.Source.Name)} {Described(p.Source, p.Target)} into {Described(p.Target, p.Source)}")
                .ToList();
            if (misfits.Count > 0)
            {
                return SqlServerCopyPlan.Refused($"Some values could change on the way: {string.Join("; ", misfits)}. Change the target's columns, or copy into a new table.");
            }

            var notes = new List<string>();
            if (filled.Count > 0)
            {
                notes.Add($"SQL Server fills these columns of the target itself, so their values were not copied: {string.Join(", ", filled)}.");
            }
            if (target.InsertTriggers.Count > 0)
            {
                notes.Add($"The target has triggers, which run for the rows that are added and may change or remove them or add others: {string.Join(", ", target.InsertTriggers.Select(t => Quote(t.Name)))}.");
            }
            AddValueNotes(notes, source, writes);

            return new SqlServerCopyPlan
            {
                Select = Select(source.Table, writes),
                Writes = writes,
                WritesIdentity = pairs.Any(p => p.Target.IsIdentity),
                Skipped = skipped,
                Notes = notes
            };
        }

        // The target column of the same name; without one, the only one whose name differs in case alone, unless another source
        // column has that name exactly or also differs in case alone (two names in a case-sensitive database).
        // Also for a copy from another database type (SqlServerTransferSql).
        internal static TTarget? Match<TSource, TTarget>(string name, IReadOnlyList<TSource> source, IReadOnlyList<TTarget> target,
            Func<TSource, string> sourceName, Func<TTarget, string> targetName) where TTarget : class
        {
            if (target.FirstOrDefault(column => targetName(column) == name) is { } exact)
            {
                return exact;
            }
            bool IsName(string other) => string.Equals(other, name, StringComparison.OrdinalIgnoreCase);
            var candidates = target.Where(column => IsName(targetName(column))).ToList();
            return candidates.Count == 1 && source.Count(column => IsName(sourceName(column))) == 1 ? candidates[0] : null;
        }

        // Whether every value of one column goes into the other unchanged, or is refused with an error (a text that is too long,
        // a number that is too big). What SQL Server or SqlBulkCopy would round, cut or replace without one doesn't fit.
        // A shorter text in char and nchar gets their blanks at the end: the type says so, and SQL Server calls the two equal.
        internal static bool Fits(SqlServerColumnInfo source, SqlServerColumnInfo target, bool sameDatabase)
        {
            if (target.IsEncrypted)
            {
                return false;
            }
            var from = source.BaseTypeName;
            var to = target.BaseTypeName;
            // A CLR type by its name; only these have no built-in type under them.
            if (from is null || to is null)
            {
                return from is null && to is null && source.TypeSchema == target.TypeSchema && source.TypeName == target.TypeName;
            }
            return from switch
            {
                "bit" => to is "bit" || IsWholeNumber(to),
                "tinyint" or "smallint" => IsWholeNumber(to) || IsDecimal(to) || to is "money" or "smallmoney" or "float" or "real",
                "int" => IsWholeNumber(to) || IsDecimal(to) || to is "money" or "smallmoney" or "float",
                "bigint" => IsWholeNumber(to) || IsDecimal(to) || to is "money" or "smallmoney",
                "decimal" or "numeric" => (IsDecimal(to) && target.Scale >= source.Scale) || (to is "money" or "smallmoney" && source.Scale <= 4)
                    || (IsWholeNumber(to) && source.Scale == 0),
                "money" or "smallmoney" => to is "money" or "smallmoney" || (IsDecimal(to) && target.Scale >= 4),
                "real" => to is "real" or "float",
                "float" => to is "float",
                "date" => to is "date" or "datetime2" or "datetime",
                "smalldatetime" => to is "smalldatetime" or "datetime" or "datetime2",
                "datetime" => to is "datetime" || (to is "datetime2" && target.Scale >= 3),
                "time" or "datetime2" or "datetimeoffset" => to == from && target.Scale >= source.Scale,
                "nchar" or "nvarchar" or "ntext" => IsUnicodeText(to),
                "char" or "varchar" or "text" => IsUnicodeText(to)
                    || (IsAnsiText(to) && source.CodePage == target.CodePage && (target.IsAnsiPadded || !source.IsAnsiPadded || to == "text")),
                "binary" or "varbinary" or "image" or "timestamp" => (to is "varbinary" && (target.IsAnsiPadded || !source.IsAnsiPadded)) || to is "image"
                    || (to is "binary" && from is "binary" or "timestamp" && source.MaxLength == target.MaxLength),
                // A collection rewrites values (1.50 becomes 1.5), but not those that went through the same one already.
                "xml" => to == from && ((target.XmlCollection is null && !target.IsXmlCollectionHidden)
                    || (sameDatabase && target.XmlCollection is not null && source.XmlCollection == target.XmlCollection
                        && source.XmlCollectionSchema == target.XmlCollectionSchema && source.IsXmlDocument == target.IsXmlDocument)),
                "uniqueidentifier" or "sql_variant" or "hierarchyid" or "geometry" or "geography" => to == from,
                _ => false
            };
        }

        // The types whose values were checked to arrive unchanged. Not here: json and vector (SQL Server 2025).
        private static bool IsKnown(string? type)
            => type is null or "bit" or "float" or "real" or "money" or "smallmoney" or "date" or "time" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset"
                or "binary" or "varbinary" or "image" or "timestamp" or "uniqueidentifier" or "xml" or "sql_variant" or "hierarchyid" or "geometry" or "geography"
                || IsWholeNumber(type) || IsDecimal(type) || IsUnicodeText(type) || IsAnsiText(type);

        private static bool IsWholeNumber(string type) => type is "tinyint" or "smallint" or "int" or "bigint";
        private static bool IsDecimal(string type) => type is "decimal" or "numeric";
        private static bool IsUnicodeText(string? type) => type is "nchar" or "nvarchar" or "ntext";
        private static bool IsAnsiText(string? type) => type is "char" or "varchar" or "text";

        // ---- The rows ----

        // The source's SELECT: first a check column, which is always NULL or an error, then the columns to write.
        private static string Select(SqlServerTableInfo table, IReadOnlyList<SqlServerCopyWrite> writes)
        {
            var checks = writes.SelectMany((write, index) => Checks(write.Source)
                .Select(check => $" WHEN {check.Condition} THEN CONVERT(int, N'{check.Marker}{index.ToString(CultureInfo.InvariantCulture)}')")).ToList();
            var check = checks.Count > 0 ? $"CASE{string.Concat(checks)} END" : "NULL";
            return $"SELECT {check}, {string.Join(", ", writes.Select(Value))} FROM {Qualified(table.Schema, table.Name)}";
        }

        // Conditions that are true for a value SqlBulkCopy would change without an error; none for most types.
        // - Text with half a surrogate pair (half an emoji, what cutting text to a length leaves): it would become U+FFFD. UTF-8
        //   can't hold it either, so a round trip shows it; only rows with any surrogate pay for that.
        // - Chinese, Japanese or Korean varchar text with bytes that are no character, or a second code for one: SqlClient reads text
        //   as Unicode and writes the first code. SQL Server's own round trip changes exactly the same ones. UTF-8 text too: a
        //   varchar(max) can hold bytes that are no UTF-8, and SqlClient replaces or drops them.
        // - A varchar text of more than 4,000 bytes in a sql_variant: SqlClient sends it in the target database's code page.
        // - XML that has blanks between elements only because it was stored with them kept: they would be dropped.
        private static IEnumerable<(string Marker, string Condition)> Checks(SqlServerColumnInfo column)
        {
            var name = Quote(column.Name);
            switch (column.BaseTypeName)
            {
                case "nchar" or "nvarchar":
                    return [(CheckMarker, HalfPair(name))];
                case "ntext":
                    return [(CheckMarker, HalfPair($"CONVERT(nvarchar(max), {name})"))];
                case "sql_variant":
                    return [(CheckMarker, $"(SQL_VARIANT_PROPERTY({name}, 'BaseType') IN (N'nchar', N'nvarchar') AND {HalfPair($"CONVERT(nvarchar(4000), {name})")})"),
                        (LongVariantMarker, $"(SQL_VARIANT_PROPERTY({name}, 'BaseType') IN (N'char', N'varchar') AND DATALENGTH({name}) > 4000)")];
                case "char" or "varchar" or "text" when column.CodePage is 932 or 936 or 949 or 950 or 65001:
                    var bytes = column.BaseTypeName == "text" ? $"CONVERT(varchar(max), {name})" : name;
                    return [(CheckMarker, $"(CONVERT(varbinary(max), CONVERT(varchar(max), CONVERT(nvarchar(max), {bytes}))) <> CONVERT(varbinary(max), {bytes}))")];
                case "xml":
                    var text = XmlText(name);
                    return [(CheckMarker, $"(CONVERT(varbinary(max), CONVERT(nvarchar(max), CONVERT(xml, {text}), 1)) <> CONVERT(varbinary(max), {text}))")];
                default:
                    return [];
            }
        }

        private static string HalfPair(string text)
            => $"({text} COLLATE Latin1_General_BIN2 LIKE N'%[' + NCHAR(0xD800) + N'-' + NCHAR(0xDFFF) + N']%'"
                + $" AND CONVERT(varbinary(max), CONVERT(nvarchar(max), CONVERT(varchar(max), {text} COLLATE Latin1_General_100_BIN2_UTF8))) <> CONVERT(varbinary(max), {text}))";

        // How the value travels.
        private static string Value(SqlServerCopyWrite write)
        {
            var column = write.Source;
            var name = Quote(column.Name);
            // A CLR value's bytes: SqlClient can read it as a value only with Microsoft's own package.
            if (column.BaseTypeName is null or "hierarchyid" or "geometry" or "geography")
            {
                return $"CONVERT(varbinary(max), {name})";
            }
            if (column.BaseTypeName == "xml")
            {
                return XmlText(name);
            }
            // SqlBulkCopy can't make a decimal of money by itself (InvalidCastException). Both have four decimals.
            if (column.BaseTypeName is "money" or "smallmoney" && IsDecimal(write.TargetType ?? ""))
            {
                return $"CONVERT(decimal(19, 4), {name})";
            }
            // SqlBulkCopy refuses text whose collation is of another language than the target column's.
            if (write.TargetCollation is null || column.ColumnCollation is null || write.TargetCollation == column.ColumnCollation)
            {
                return name;
            }
            // COLLATE changes varchar text to the new collation's code page, with a "?" for what that lacks. So text for a Unicode
            // column becomes Unicode first; otherwise the code pages are the same (Fits).
            var unicode = IsUnicodeText(write.TargetType);
            var text = column.BaseTypeName switch
            {
                "text" => $"CONVERT({(unicode ? "n" : "")}varchar(max), {name})",
                "ntext" => $"CONVERT(nvarchar(max), {name})",
                "char" or "varchar" when unicode => $"CONVERT(nvarchar({(column.MaxLength is > 0 and <= 4000 ? column.MaxLength.ToString(CultureInfo.InvariantCulture) : "max")}), {name})",
                _ => name
            };
            return $"{text} COLLATE {write.TargetCollation}";
        }

        // Style 1 keeps every blank, and the text has characters such as a carriage return as references (&#x0D;). SqlClient's own
        // reading of an xml value loses those.
        private static string XmlText(string name) => $"CONVERT(nvarchar(max), {name}, 1)";

        // Why the three counts don't say that every row arrived, or null when they do. sent: the source's own count. Without any
        // row, inserted is the count of whatever ran last, in a trigger for example.
        internal static string? CountProblem(long? sent, long received, long inserted)
            => received > 0 && inserted != received ? $"The target took only {inserted} of {received} rows: it has a unique index that leaves out duplicates (IGNORE_DUP_KEY)."
                : sent != received ? $"The source sent {sent?.ToString(CultureInfo.InvariantCulture) ?? "an unknown number of"} rows, but {received} arrived."
                : null;

        // Plain text for the errors of the rows that don't explain themselves, or null.
        internal static string? RowProblem(Exception error, IReadOnlyList<SqlServerCopyWrite> writes)
        {
            if (error is SqlException sql)
            {
                foreach (SqlError part in sql.Errors)
                {
                    if (part.Number == ConversionFailed && CheckProblem(part.Message, writes) is { } problem)
                    {
                        return problem;
                    }
                    if (part.Number == InvalidColumnLength)
                    {
                        return "A value is too long for its column in the target.";
                    }
                }
                return null;
            }
            // SqlBulkCopy's own checks; the inner text names the two types or the value.
            return error is OverflowException or SqlTypeException or InvalidCastException or (InvalidOperationException and not ObjectDisposedException)
                ? $"A value doesn't fit into its column in the target. {(error.InnerException ?? error).Message}"
                : null;
        }

        // What the error of Select's check column means, or null when the text isn't one's.
        internal static string? CheckProblem(string error, IReadOnlyList<SqlServerCopyWrite> writes)
        {
            var marker = error.Contains(LongVariantMarker, StringComparison.Ordinal) ? LongVariantMarker : CheckMarker;
            var start = error.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0)
            {
                return null;
            }
            var digits = string.Concat(error.Skip(start + marker.Length).TakeWhile(char.IsAsciiDigit));
            if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= writes.Count)
            {
                return null;
            }
            var column = writes[index].Source;
            return marker == LongVariantMarker
                ? $"The sql_variant column {Quote(column.Name)} has a varchar text of more than 4,000 bytes. The copy could change characters in it."
                : column.BaseTypeName == "xml"
                ? $"Column {Quote(column.Name)} has XML that was stored with the blanks between its elements kept. The copy would lose them."
                : IsAnsiText(column.BaseTypeName)
                ? $"Column {Quote(column.Name)} has text with bytes that are no character of its code page ({column.CodePage}), or a second code for one. The copy would change them."
                : $"Column {Quote(column.Name)} has text with half a character in it, for example an emoji that was cut in two. The copy would change it.";
        }

        // ---- What the user is told ----

        // What can't be copied at all.
        private static string? SourceProblem(SqlServerTableInfo table, IEnumerable<SqlServerColumnInfo> copied)
        {
            if (table.IsNode || table.IsEdge)
            {
                return "The source is a graph table. Its nodes and edges belong to their own database, so it can't be copied.";
            }
            foreach (var column in copied)
            {
                if (column.IsEncrypted)
                {
                    return $"Column {Quote(column.Name)} is encrypted (Always Encrypted), and the app doesn't have its key.";
                }
                if (!IsKnown(column.BaseTypeName))
                {
                    return $"Column {Quote(column.Name)} has the type {column.BaseTypeName}, which the app can't copy yet.";
                }
                if (column.IsMaskedForLogin)
                {
                    return $"Column {Quote(column.Name)} is {(column.IsComputed ? "computed, and the table has columns that are " : "")}masked for the source login, so the copy would hold made-up values. The login needs the UNMASK permission.";
                }
            }
            return null;
        }

        private static string NotMade(SqlServerTableParts source)
        {
            var keys = source.Indexes.Where(i => i.IsUniqueConstraint).Select(i => new SqlServerLeftOutInfo { What = "unique constraints", Name = i.Name });
            var checks = source.Checks.Select(c => new SqlServerLeftOutInfo { What = "check constraints", Name = c.Name });
            var foreignKeys = source.ForeignKeys.Select(f => new SqlServerLeftOutInfo { What = "foreign keys", Name = f.Name });
            var indexes = source.Indexes.Where(i => !i.IsConstraint).Select(i => new SqlServerLeftOutInfo { What = "indexes", Name = i.Name });
            return SqlServerTableScript.Names([.. keys, .. checks, .. foreignKeys, .. indexes, .. source.LeftOut]);
        }

        private static void AddValueNotes(List<string> notes, SqlServerTableParts source, List<SqlServerCopyWrite> writes)
        {
            foreach (var write in writes.Where(w => w.Source.BaseTypeName == "sql_variant"))
            {
                notes.Add($"The values of the sql_variant column {Quote(write.Source.Name)} are the same, but some have a wider type now (nvarchar for varchar, datetime for smalldatetime, the longest decimal).");
            }
            if (source.Table.HasRowFilter)
            {
                notes.Add("The source has a row-level security policy: only the rows its login may see were copied.");
            }
        }

        private static bool IsSame(SqlServerUserType type, SqlServerColumnInfo column)
            => type.Schema == column.TypeSchema && type.Name == column.TypeName && type.BaseTypeName == column.BaseTypeName
                && type.MaxLength == column.MaxLength && type.Precision == column.Precision && type.Scale == column.Scale
                && type.Collation == column.ColumnCollation;

        private static string Type(SqlServerColumnInfo column) => Qualified(column.TypeSchema, column.TypeName);

        // Without its alias type's name.
        private static string BaseTypeText(SqlServerColumnInfo column)
            => SqlServerTableScript.TypeText(new SqlServerColumnInfo
            {
                TypeName = column.BaseTypeName!, MaxLength = column.MaxLength, Precision = column.Precision, Scale = column.Scale
            });

        // The type, with the collation when only that tells the two apart.
        private static string Described(SqlServerColumnInfo column, SqlServerColumnInfo other)
        {
            var text = column.BaseTypeName is null ? Type(column)
                : column.XmlCollection is not null ? $"xml with the XML schema collection {Qualified(column.XmlCollectionSchema!, column.XmlCollection)}, which can rewrite values"
                : column.IsXmlCollectionHidden ? "xml with an XML schema collection, which can rewrite values"
                : BaseTypeText(column);
            return (column.IsEncrypted ? "an encrypted " : "") + text
                + (IsAnsiText(column.BaseTypeName) && IsAnsiText(other.BaseTypeName) && column.CodePage != other.CodePage ? $" ({column.ColumnCollation})" : "");
        }
    }
}

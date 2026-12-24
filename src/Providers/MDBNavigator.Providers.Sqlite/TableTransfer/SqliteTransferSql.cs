using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;
using static MDBNavigator.Providers.Sqlite.SqliteIdentifier;

namespace MDBNavigator.Providers.Sqlite
{
    // What a copy from another database type does in this file, worked out before anything is written. Columns: those that get values, in the source's order; they mean
    // nothing when the review has a Blocker. The new table is the review's CreateTable.
    internal sealed record SqliteTransferPlan(TransferReview Review, IReadOnlyList<SqliteTransferColumn> Columns);

    // The rules and the SQL text of a copy from another database type: what a shared column becomes in a new table, and which one goes into which column of an existing
    // one. Pure, so every rule has a unit test. The words are those of PostgresTransferSql wherever the facts are the same.
    internal static class SqliteTransferSql
    {
        // Every number with so many digits is the same again after it was a floating-point number.
        private const int SafeDigits = 15;

        // ---- A new table ----

        // whyNot: asks SQLite about the CREATE TABLE. fileProblem: why nothing can be written into this file.
        internal static SqliteTransferPlan Create(SharedTable source, string schema, string table, string? fileProblem, Func<string, string?> whyNot)
        {
            var key = source.Key;
            var columns = source.Columns.Select(column => new SqliteTransferColumn(column, NewColumn(column, key), isStrict: false)).ToList();
            var numbered = columns.FirstOrDefault(column => column.Target.IsRowNumber && column.Source.IsNumbered);
            var lines = columns.Select(column => $"{column.Target.Quoted} {column.Target.DeclaredType}{(column.Target.IsNullable ? "" : " NOT NULL")}").ToList();
            if (key.Count > 0)
            {
                // With the table: SQLite can't add a key later.
                lines.Add($"PRIMARY KEY ({string.Join(", ", key.Select(column => Quote(column.Name)))}{(numbered is null ? "" : " AUTOINCREMENT")})");
            }
            var createTable = $"CREATE TABLE {Quote(table)} (\n    {string.Join(",\n    ", lines)}\n);";

            var remarks = new List<TransferRemark>();
            var badName = SharedValue.Read(SharedType.Text(), table).Problem ?? source.Columns.Select(column => SharedValue.Read(SharedType.Text(), column.Name).Problem).FirstOrDefault(problem => problem is not null);
            if ((SchemaProblem(schema) ?? fileProblem ?? (badName is null ? whyNot(createTable) : $"SQLite can't have one of the names: {badName}.")) is { } blocker)
            {
                remarks.Add(Blocks(blocker));
            }
            if (columns.Any(column => column.Source.Type is { Kind: SharedTypeKind.Text, MaxLength: not null } or { Kind: SharedTypeKind.Decimal, Precision: not null }))
            {
                remarks.Add(Loss("SQLite doesn't check the limits in a type: a varchar(20) takes longer texts, and a decimal(10,2) numbers with more digits."));
            }
            var reviews = columns.Select(column => TransferColumnReview.Of(column.Source, column.Target.Name, column.Target.DeclaredType,
                [.. NewColumnRemarks(column), .. Remarks(column)], StopsIf(column))).ToList();
            return new SqliteTransferPlan(TransferReview.Of(source, reviews, remarks, createTable), columns);
        }

        internal static string? SchemaProblem(string schema) => schema == SqliteSchemaReader.MainSchema ? null : "A SQLite file has one schema: main.";

        // As SQLite would describe it after CREATE TABLE.
        private static SqliteEditColumn NewColumn(SharedColumn column, IReadOnlyList<SharedColumn> key)
        {
            var type = NewType(column.Type);
            return new SqliteEditColumn(column.Name, type, SqliteEditValue.AffinityOf(type, isStrict: false))
            {
                KeyPosition = key.Contains(column) ? column.KeyPosition : null,
                IsNullable = column.IsNullable && column.KeyPosition is null,
                // SQLite's rule: the only column of the key, and the type is this word.
                IsRowNumber = key.Count == 1 && key[0] == column && type == "integer",
            };
        }

        // SQLite reads the names of types only for whether they are for numbers, texts or blobs. Those that say it are kept, for other programs and for the way back.
        // One like date or json would make a column for numbers: 5 as JSON would be the number 5, and day >= '2024' true for every row.
        private static string NewType(SharedType type) => type.Kind switch
        {
            SharedTypeKind.Boolean => "boolean",
            SharedTypeKind.Int16 or SharedTypeKind.Int32 or SharedTypeKind.Int64 => "integer",
            SharedTypeKind.Decimal => type.Precision is null ? "numeric" : string.Create(CultureInfo.InvariantCulture, $"decimal({type.Precision},{type.Scale})"),
            SharedTypeKind.Float32 or SharedTypeKind.Float64 => "real",
            SharedTypeKind.Text when type.MaxLength is > 0 and { } length => string.Create(CultureInfo.InvariantCulture, $"varchar({length})"),
            SharedTypeKind.Binary => "blob",
            SharedTypeKind.Text or SharedTypeKind.Date or SharedTypeKind.Time or SharedTypeKind.DateTime or SharedTypeKind.Instant or SharedTypeKind.Uuid or SharedTypeKind.Json => "text",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown shared type.")
        };

        // What the pair's own remarks don't say.
        private static IEnumerable<TransferRemark> NewColumnRemarks(SqliteTransferColumn column)
        {
            var type = column.Source.Type;
            if (type is { Kind: SharedTypeKind.Binary, MaxLength: { } bytes })
            {
                yield return Loss(string.Create(CultureInfo.InvariantCulture, $"The limit of {bytes} bytes is not kept: SQLite checks none."));
            }
            if (WrittenAs(type) is { } example)
            {
                yield return Fact($"SQLite has no type for this: the values are texts, written as {example}.");
            }
            if (column.Target.IsRowNumber)
            {
                yield return Fact(column.Source.IsNumbered
                    ? "SQLite numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."
                    : "SQLite gives a new row without a value here the next number by itself.");
            }
            else if (column.Source.IsNumbered)
            {
                yield return Loss("The new column is a plain number, and SQLite won't number new rows by itself: it numbers only a whole number that is the whole primary key.");
            }
        }

        // Of a type that becomes text in a new table. Null: it is one already, or doesn't.
        private static string? WrittenAs(SharedType type) => type.Kind switch
        {
            SharedTypeKind.Date => "2024-01-31",
            SharedTypeKind.Time => "13:45:00",
            SharedTypeKind.DateTime => "2024-01-31 13:45:00",
            SharedTypeKind.Instant => "2024-01-31 13:45:00+01:00",
            SharedTypeKind.Uuid => "0f8fad5b-d9cb-469f-a165-70867728950e",
            SharedTypeKind.Json => "in the source",
            _ => null
        };

        // ---- An existing table ----

        internal static SqliteTransferPlan Append(SharedTable source, SqliteEditTable target, bool hasTriggers, string? fileProblem)
        {
            var remarks = new List<TransferRemark>();
            if ((fileProblem ?? SqliteTableCopySql.WhyNotInto(target)) is { } blocker)
            {
                remarks.Add(Blocks(blocker));
            }
            if (hasTriggers)
            {
                remarks.Add(Fact("The target has triggers. Those for new rows run, and may change the copied rows or add others."));
            }
            var columns = new List<SqliteTransferColumn>();
            var reviews = new List<TransferColumnReview>();
            foreach (var column in source.Columns)
            {
                if (SqliteTableCopySql.Match(column.Name, source.Columns.Select(other => other.Name), target.Columns) is not { } match)
                {
                    reviews.Add(TransferColumnReview.Skipped(column));
                }
                else if (match.IsGenerated)
                {
                    reviews.Add(TransferColumnReview.NotWritten(column, "SQLite computes the target's column itself"));
                }
                else
                {
                    var into = new SqliteTransferColumn(column, match, target.IsStrict);
                    columns.Add(into);
                    reviews.Add(Fits(into) ? TransferColumnReview.Of(column, match.Name, match.TypeName, Remarks(into), StopsIf(into))
                        : TransferColumnReview.Of(column, match.Name, match.TypeName, [Blocks($"Its values can't go into the target's column, which is {match.TypeName}.")]));
                }
            }
            remarks.AddRange(SqliteTableCopySql.Missing(target, columns.Select(column => column.Target)).Select(missing => Blocks(SqliteTableCopySql.NeedsAValue(missing))));
            return new SqliteTransferPlan(TransferReview.Of(source, reviews, remarks, null), columns);
        }

        // ---- One column into another ----

        internal static bool IsNumber(SharedType type)
            => type.Kind is SharedTypeKind.Int16 or SharedTypeKind.Int32 or SharedTypeKind.Int64 or SharedTypeKind.Decimal or SharedTypeKind.Float32 or SharedTypeKind.Float64;

        private static bool IsFloat(SharedType type) => type.Kind is SharedTypeKind.Float32 or SharedTypeKind.Float64;

        // Whether any of the source's values can go into the target's column.
        internal static bool Fits(SqliteTransferColumn column)
        {
            var from = column.Source.Type;
            return column.Kind switch
            {
                SqliteTransferKind.Anything => true,
                SqliteTransferKind.Blob => from.Kind == SharedTypeKind.Binary,
                _ when from.Kind == SharedTypeKind.Binary => false,
                SqliteTransferKind.Text => true,
                SqliteTransferKind.Number or SqliteTransferKind.Boolean => IsNumber(from) || from.Kind is SharedTypeKind.Boolean or SharedTypeKind.Text,
                // A date is a date and time for SQLite's functions too.
                _ => from.Kind == SharedTypeKind.Text || from.Kind == column.Means!.Kind || (from.Kind == SharedTypeKind.Date && column.Means.Kind == SharedTypeKind.DateTime)
            };
        }

        // As TransferColumnReview has it: the same as SqliteTransferColumn.Read, said beforehand.
        internal static string? StopsIf(SqliteTransferColumn column)
        {
            var type = column.Source.Type;
            var stops = new List<string>();
            var isNumber = column.Kind is SqliteTransferKind.Number or SqliteTransferKind.Anything;
            if (isNumber && IsFloat(type))
            {
                stops.Add("a number is NaN, which SQLite doesn't have");
            }
            if (isNumber && (type.Kind == SharedTypeKind.Decimal && type.Precision is null or > SafeDigits || (type.Kind == SharedTypeKind.Int64 && column.Target.Affinity == SqliteAffinity.Real)))
            {
                stops.Add(type is { Kind: SharedTypeKind.Decimal, Scale: 0 } && column.Target.Affinity != SqliteAffinity.Real
                    ? "a number is beyond the whole numbers of 64 bits" : "a number has more digits than SQLite keeps (about 16)");
            }
            if (column.TakesWholeOnly && (IsFloat(type) || type.Kind is SharedTypeKind.Text or SharedTypeKind.Json || (type.Kind == SharedTypeKind.Decimal && type.Scale is null or > 0)))
            {
                stops.Add("a number isn't a whole number of 64 bits, because the target is a STRICT table");
            }
            if (column.Kind == SqliteTransferKind.Boolean && IsNumber(type))
            {
                stops.Add("a number isn't 0 or 1");
            }
            if (type.Kind is SharedTypeKind.Text or SharedTypeKind.Json)
            {
                if (column.Kind == SqliteTransferKind.Number)
                {
                    stops.Add("a text isn't written exactly as a number is, or has more digits than SQLite keeps (about 16)");
                }
                else if (column.Kind == SqliteTransferKind.Boolean)
                {
                    stops.Add("a text isn't true or false, 1 or 0");
                }
                else if (column.Kind != SqliteTransferKind.Text && column.IsForNumbers)
                {
                    stops.Add("a text is a number written in another way than SQLite's (007, 1.50)");
                }
            }
            if (column.Source.IsNullable && !column.TakesNull)
            {
                stops.Add("a value is NULL");
            }
            return stops.Count == 0 ? null : string.Join(", or if ", stops);
        }

        private static IEnumerable<TransferRemark> Remarks(SqliteTransferColumn column)
        {
            if (IsFloat(column.Source.Type) && column.Kind is SqliteTransferKind.Number or SqliteTransferKind.Anything)
            {
                yield return Fact("A negative zero (-0) is stored as 0.");
            }
        }

        private static TransferRemark Fact(string text) => new(TransferRemarkWeight.Fact, text);

        private static TransferRemark Loss(string text) => new(TransferRemarkWeight.Loss, text);

        private static TransferRemark Blocks(string text) => new(TransferRemarkWeight.Blocks, text);
    }
}

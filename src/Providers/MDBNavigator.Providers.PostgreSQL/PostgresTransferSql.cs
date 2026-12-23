using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    // What a copy from another database type does on this server, worked out before anything is written.
    // Review: for the user. Columns: those that get values, in the source's order. NewTable: the statement that makes the table,
    // without its key; null for an existing table. AddPrimaryKey: null when there is none to make. CanLockTarget: of an existing table. All but
    // Review mean nothing when that has a Blocker.
    internal sealed record PostgresTransferPlan(TransferReview Review, IReadOnlyList<PostgresTransferColumn> Columns, string? NewTable, string? AddPrimaryKey, bool CanLockTarget);

    // The rules and the SQL text of a copy from another database type: what a shared column becomes in a new table, and which one
    // goes into which column of an existing table. Pure, so every rule has a unit test.
    // A value is what its shared text says: a pair is allowed when the target's column gives the same text back, or refuses the
    // value, or when a remark says what it changes. PostgresTransferColumn decides that for each value; StopsIf here says the same
    // beforehand. The words are those of SqlServerTransferSql wherever the facts are the same.
    internal static class PostgresTransferSql
    {
        // The longest varchar(n), the most digits of numeric(p, s), and the most columns of a table.
        private const int MaxCharacters = 10_485_760;
        private const int MaxPrecision = 1000;
        internal const int MaxColumns = 1600;

        // Of a numeric without limits (tried).
        internal const int MostWholeDigits = 131_072;
        internal const int MostPlaces = 16_383;

        // An index takes 2,704 bytes for a row, with a few for itself. Less when it can compress the values.
        private const int SafeKeyBytes = 2_600;

        // Every table has these. A column with one of these names in capitals is allowed.
        private static readonly IReadOnlySet<string> HiddenColumns = new HashSet<string>(StringComparer.Ordinal) { "tableoid", "xmin", "cmin", "xmax", "cmax", "ctid" };

        // ---- A new table ----

        // unwritable: the names that the database's encoding lacks a character of (PostgresEncoding.UnwritableAsync).
        internal static PostgresTransferPlan Create(SharedTable source, string schema, string table, string database, PostgresNewTable place, PostgresEncoding encoding, IReadOnlySet<string> unwritable)
        {
            var remarks = new List<TransferRemark>();
            string? NameProblem(string what, string name) => InvalidName(what, name)
                ?? (unwritable.Contains(name) ? $"The {what} name has a character that the database's encoding lacks ({encoding.Name})." : null);

            if (NameProblem("table", table) is { } nameProblem)
            {
                remarks.Add(Blocks(nameProblem));
            }
            else if (!place.HasSchema)
            {
                remarks.Add(Blocks($"Schema {schema} does not exist in {database}."));
            }
            else if (place.IsTaken)
            {
                remarks.Add(Blocks($"Something named {schema}.{table} already exists in {database}. Choose another name, or add the rows to it if it is a table."));
            }
            if (source.Columns.Count > MaxColumns)
            {
                remarks.Add(Blocks(string.Create(CultureInfo.InvariantCulture, $"A table can have at most {MaxColumns:N0} columns in PostgreSQL, and this one has {source.Columns.Count:N0}.")));
            }

            var columns = source.Columns.Select(column => new PostgresTransferColumn(column, NewColumn(column), encoding)).ToList();
            var key = source.Key.Select(column => columns.First(c => c.Source == column)).ToList();
            var hasLongKey = key.Sum(column => KeyBytes(column.Source.Type)) > SafeKeyBytes;
            if (key.Any(column => column.CutsSeventhDigit))
            {
                remarks.Add(Fact("When two keys of the source differ only in the seventh digit of a second, the copy fails."));
            }

            var reviews = columns.Select(column =>
            {
                var (_, stopsIf, remarksOfPair) = Pair(column.Source, column.Target, encoding);
                if (hasLongKey && key.Contains(column) && column.Source.Type.Kind is SharedTypeKind.Text or SharedTypeKind.Binary)
                {
                    stopsIf = (stopsIf is null ? "" : stopsIf + ", or if ") + "the values of a key take more than about 2,700 bytes";
                }
                IEnumerable<TransferRemark> name = NameProblem("column", column.Source.Name) is { } problem ? [Blocks(problem)] : [];
                return TransferColumnReview.Of(column.Source, column.Source.Name, column.Target.DataType, [.. name, .. NewColumnRemarks(column.Source, column.Target), .. remarksOfPair], stopsIf);
            }).ToList();

            // BY DEFAULT and not ALWAYS: the rows can also be added by hand, with their numbers.
            var lines = columns.Select(column => $"{Quote(column.Target.Name)} {column.Target.DataType}{(column.Target.IsNewIdentity ? " GENERATED BY DEFAULT AS IDENTITY" : "")}{(column.Target.IsNotNull ? " NOT NULL" : "")}").ToList();
            var keyLine = key.Count == 0 ? null : $"PRIMARY KEY ({string.Join(", ", key.Select(column => Quote(column.Target.Name)))})";
            return new PostgresTransferPlan(
                TransferReview.Of(source, reviews, remarks, CreateTable(schema, table, keyLine is null ? lines : lines.Append(keyLine))),
                columns, CreateTable(schema, table, lines), keyLine is null ? null : $"ALTER TABLE {Quote(schema)}.{Quote(table)} ADD {keyLine};", false);
        }

        // As the script generator lays it out. Names always in quotes, so they are kept as they are.
        private static string CreateTable(string schema, string table, IEnumerable<string> lines)
            => $"CREATE TABLE {Quote(schema)}.{Quote(table)} (\n    {string.Join(",\n    ", lines)}\n);";

        // A name that PostgreSQL can't have is quoted all the same: the review shows its statement, and the copy is blocked.
        private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

        // As the catalog would have it after CREATE TABLE.
        private static PostgresTransferTargetColumn NewColumn(SharedColumn column)
        {
            var type = column.Type;
            // The type as format_type writes it, so that the review, the statement and the tree say the same.
            var (dataType, typeId, modifier) = type.Kind switch
            {
                SharedTypeKind.Boolean => ("boolean", 16, -1),
                SharedTypeKind.Int16 => ("smallint", 21, -1),
                SharedTypeKind.Int32 => ("integer", 23, -1),
                SharedTypeKind.Int64 => ("bigint", 20, -1),
                SharedTypeKind.Decimal when type.Precision is <= MaxPrecision and { } precision => ($"numeric({precision},{type.Scale})", 1700, ((precision << 16) | type.Scale!.Value) + 4),
                SharedTypeKind.Decimal => ("numeric", 1700, -1),
                SharedTypeKind.Float32 => ("real", 700, -1),
                SharedTypeKind.Float64 => ("double precision", 701, -1),
                // There is no varchar(0).
                SharedTypeKind.Text when type.MaxLength is <= MaxCharacters and { } length => ($"character varying({Math.Max(length, 1)})", 1043, Math.Max(length, 1) + 4),
                SharedTypeKind.Text => ("text", 25, -1),
                SharedTypeKind.Binary => ("bytea", 17, -1),
                SharedTypeKind.Date => ("date", 1082, -1),
                SharedTypeKind.Time => ($"time({Fraction(type)}) without time zone", 1083, Fraction(type)),
                SharedTypeKind.DateTime => ($"timestamp({Fraction(type)}) without time zone", 1114, Fraction(type)),
                SharedTypeKind.Instant => ($"timestamp({Fraction(type)}) with time zone", 1184, Fraction(type)),
                SharedTypeKind.Uuid => ("uuid", 2950, -1),
                SharedTypeKind.Json => ("jsonb", 3802, -1),
                _ => throw new ArgumentOutOfRangeException(nameof(column), type, "Unknown shared type.")
            };
            var target = PostgresTransferTargetColumn.Of(column.Name, dataType, typeId, modifier, !column.IsNullable || column.KeyPosition is not null);
            target.IsNewIdentity = column.IsNumbered && WhyNoIdentity(target) is null;
            return target;
        }

        // Why PostgreSQL can't number a new column of this kind, as the end of a sentence; null when it can. A table can have
        // several identities.
        private static string? WhyNoIdentity(PostgresTransferTargetColumn column)
            => column.Kind != PostgresTransferKind.Integer ? $"it doesn't number columns of type {column.DataType}"
                : !column.IsNotNull ? "it numbers only columns that take no NULL"
                : null;

        private static int Fraction(SharedType type) => Math.Min(type.FractionDigits!.Value, PostgresTransferColumn.MostFractionDigits);

        // What the pair's own remarks don't say.
        private static IEnumerable<TransferRemark> NewColumnRemarks(SharedColumn column, PostgresTransferTargetColumn target)
        {
            var type = column.Type;
            if (type is { Kind: SharedTypeKind.Decimal, Precision: > MaxPrecision })
            {
                yield return Loss(string.Create(CultureInfo.InvariantCulture, $"The limit of {type.Precision} digits is not kept: numeric has none above {MaxPrecision}."));
            }
            if (type is { Kind: SharedTypeKind.Text, MaxLength: > MaxCharacters })
            {
                yield return Loss(string.Create(CultureInfo.InvariantCulture, $"The limit of {type.MaxLength} characters is not kept: varchar has none above {MaxCharacters}."));
            }
            if (type is { Kind: SharedTypeKind.Binary, MaxLength: { } bytes })
            {
                yield return Loss(string.Create(CultureInfo.InvariantCulture, $"The limit of {bytes} bytes is not kept: bytea has none."));
            }
            if (target.IsNewIdentity)
            {
                yield return Fact("PostgreSQL numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands.");
            }
            else if (column.IsNumbered)
            {
                yield return Loss($"The new column is a plain number, and PostgreSQL won't number new rows by itself: {WhyNoIdentity(target)}.");
            }
        }

        // The most bytes of a value in an index, roughly: only a text or bytes can be too long for one. UTF-8 has up to four bytes for
        // a character.
        private static long KeyBytes(SharedType type) => type.Kind switch
        {
            SharedTypeKind.Text => type.MaxLength is { } characters ? characters * 4L : int.MaxValue,
            SharedTypeKind.Binary => type.MaxLength ?? int.MaxValue,
            _ => 16
        };

        // ---- An existing table ----

        internal static PostgresTransferPlan Append(SharedTable source, PostgresTransferTarget target, PostgresEncoding encoding)
        {
            var remarks = new List<TransferRemark>();
            if (target.HasRowSecurity)
            {
                remarks.Add(Blocks("The target's row-level security applies to you, and PostgreSQL's COPY, which writes the rows, doesn't work with it."));
            }
            if (target.HasTriggers)
            {
                remarks.Add(Fact("The target has triggers. Those for new rows run, and may change or remove the copied rows or add others."));
            }
            if (target.HasRules)
            {
                remarks.Add(Fact("The target has rules for INSERT. PostgreSQL doesn't apply them to copied rows."));
            }

            var columns = new List<PostgresTransferColumn>();
            var reviews = new List<TransferColumnReview>();
            foreach (var column in source.Columns)
            {
                if (Match(column.Name, source.Columns, target.Columns) is not { } match)
                {
                    reviews.Add(TransferColumnReview.Skipped(column));
                }
                else if (match.IsGenerated)
                {
                    reviews.Add(TransferColumnReview.NotWritten(column, "PostgreSQL fills the target's column itself"));
                }
                else
                {
                    var (never, stopsIf, remarksOfPair) = Pair(column, match, encoding);
                    if (never is null && match is { Sequence: not null, MovesSequence: false })
                    {
                        remarksOfPair = [.. remarksOfPair, Loss("The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken.")];
                    }
                    reviews.Add(TransferColumnReview.Of(column, match.Name, match.DataType, never is null ? remarksOfPair : [Blocks(never)], stopsIf));
                    columns.Add(new PostgresTransferColumn(column, match, encoding));
                }
            }
            foreach (var missing in target.Columns.Where(column => column.IsNotNull && !column.HasDefault && !column.IsGenerated && columns.All(written => written.Target != column)))
            {
                remarks.Add(Blocks($"Column {missing.Name} of the target takes no NULL and has no default, and no column of the source goes into it."));
            }
            return new PostgresTransferPlan(TransferReview.Of(source, reviews, remarks, null), columns, null, null, target.CanLock);
        }

        // The column of the same name, or else the only one that differs only in case (the spec's decision 16, as
        // SqlServerTableCopySql.Match).
        internal static PostgresTransferTargetColumn? Match(string name, IReadOnlyList<SharedColumn> source, IReadOnlyList<PostgresTransferTargetColumn> target)
        {
            if (target.FirstOrDefault(column => column.Name == name) is { } exact)
            {
                return exact;
            }
            bool IsName(string other) => string.Equals(other, name, StringComparison.OrdinalIgnoreCase);
            var candidates = target.Where(column => IsName(column.Name)).ToList();
            return candidates.Count == 1 && source.Count(column => IsName(column.Name)) == 1 ? candidates[0] : null;
        }

        // Moves the sequence past the numbers that are in the column now. Only ahead, seen from its next number: rows that others are
        // adding, or that were deleted, can have had higher ones, and it can start higher. setval can't be undone, so when the
        // commit fails some numbers are left out, as after any failed INSERT.
        internal static string MoveSequence(string schema, string table, PostgresTransferTargetColumn column) => string.Create(CultureInfo.InvariantCulture, $"""
            select pg_catalog.setval(s.seqrelid, least(m.highest, s.seqmax))
            from (select max({Quote(column.Name)})::int8 as highest from {Quote(schema)}.{Quote(table)}) m
            cross join {column.SequenceName} n
            join pg_catalog.pg_sequence s on s.seqrelid = {column.Sequence}
            where m.highest >= n.last_value + case when n.is_called then 1 else 0 end;
            """);

        // ---- One column into another ----

        // Never: why none of the source's values can go into the target's column, as a sentence. Otherwise StopsIf (as
        // TransferColumnReview has it) and what the user should know.
        internal static (string? Never, string? StopsIf, IReadOnlyList<TransferRemark> Remarks) Pair(SharedColumn source, PostgresTransferTargetColumn target, PostgresEncoding encoding)
        {
            var type = source.Type;
            var stops = new List<string>();
            var remarks = new List<TransferRemark>();
            var fits = target.Kind switch
            {
                PostgresTransferKind.Integer => IntoInteger(type, target, stops),
                PostgresTransferKind.Numeric => IntoNumeric(type, target, stops),
                PostgresTransferKind.Real or PostgresTransferKind.Double => IntoFloat(type, target.Kind == PostgresTransferKind.Real, stops),
                PostgresTransferKind.Boolean => IntoBoolean(type, stops),
                PostgresTransferKind.Date => type.Kind == SharedTypeKind.Date,
                PostgresTransferKind.Time => type.Kind == SharedTypeKind.Time && FractionFits(source, target, encoding, stops, remarks),
                PostgresTransferKind.Timestamp => IntoTimestamp(source, target, encoding, stops, remarks),
                PostgresTransferKind.TimestampTz => type.Kind == SharedTypeKind.Instant && FractionFits(source, target, encoding, stops, remarks),
                PostgresTransferKind.Uuid => type.Kind == SharedTypeKind.Uuid,
                PostgresTransferKind.Text => IntoText(type, target, encoding, stops, remarks),
                PostgresTransferKind.Binary => type.Kind == SharedTypeKind.Binary,
                PostgresTransferKind.Json or PostgresTransferKind.Jsonb => type.Kind == SharedTypeKind.Json,
                _ => false
            };
            if (!fits && type.Kind == SharedTypeKind.Text)
            {
                fits = true;
                if (WrittenAs(target.Kind) is not null)
                {
                    stops.Add($"a text isn't exactly how a value of {target.DataType} is written");
                }
                else
                {
                    switch (target.Kind)
                    {
                        case PostgresTransferKind.Json or PostgresTransferKind.Jsonb:
                            stops.Add("a text isn't JSON");
                            break;
                        case PostgresTransferKind.Enum:
                            stops.Add($"a text isn't one of the values of {target.DataType}");
                            break;
                        case PostgresTransferKind.Xml:
                            stops.Add("a text isn't well-formed XML");
                            remarks.Add(Fact("PostgreSQL shows the values without their XML declaration."));
                            break;
                        case PostgresTransferKind.Other:
                            stops.Add($"PostgreSQL can't read a text as {target.DataType}");
                            remarks.Add(Loss($"PostgreSQL reads each text as {target.DataType} by its own rules: it can round it, shorten it or write it in another way."));
                            break;
                        default:
                            fits = false;
                            break;
                    }
                }
            }
            if (!fits)
            {
                return ($"Its values can't go into the target's column, which is {target.DataType}.", null, []);
            }
            if (target.Kind == PostgresTransferKind.Jsonb)
            {
                stops.Add("JSON has the character \\u0000 or half of a surrogate pair in a text, or a number beyond numeric");
                remarks.Add(Loss("JSON is kept by its value, not character by character: jsonb drops blanks and the order of the names, and when a name comes twice it keeps the last one."));
            }
            if (target.Kind == PostgresTransferKind.TimestampTz)
            {
                remarks.Add(Loss("PostgreSQL keeps the moment, not the offset it was written in."));
            }
            if (IsFloat(type) && target.Kind is PostgresTransferKind.Integer or PostgresTransferKind.Numeric)
            {
                remarks.Add(Fact("A negative zero (-0) is stored as 0."));
            }
            if (type.Kind is SharedTypeKind.Text or SharedTypeKind.Json && WrittenAs(target.Kind) is null)
            {
                if (type.Kind == SharedTypeKind.Text)
                {
                    stops.Add("a text has the character U+0000, which PostgreSQL can't store");
                }
                if (encoding.Converts)
                {
                    stops.Add($"a text has a character that the database's encoding lacks ({encoding.Name})");
                }
            }
            if (source.IsNullable && target.IsNotNull)
            {
                stops.Add("a value is NULL");
            }
            return (null, stops.Count == 0 ? null : string.Join(", or if ", stops), remarks);
        }

        // The shared type whose text a value of the target's type has: a text that is exactly that goes into the column. Null: no
        // text does, or PostgreSQL decides.
        internal static SharedType? WrittenAs(PostgresTransferKind kind) => kind switch
        {
            PostgresTransferKind.Integer => SharedType.Int64,
            PostgresTransferKind.Numeric => SharedType.Decimal(),
            PostgresTransferKind.Real => SharedType.Float32,
            PostgresTransferKind.Double => SharedType.Float64,
            PostgresTransferKind.Boolean => SharedType.Boolean,
            PostgresTransferKind.Date => SharedType.Date,
            PostgresTransferKind.Time => SharedType.Time(SharedType.MaxFractionDigits),
            PostgresTransferKind.Timestamp => SharedType.DateTime(SharedType.MaxFractionDigits),
            PostgresTransferKind.TimestampTz => SharedType.Instant(SharedType.MaxFractionDigits),
            PostgresTransferKind.Uuid => SharedType.Uuid,
            _ => null
        };

        // The digits of the largest number; null when it isn't a whole-number type.
        private static int? WholeDigits(SharedType type) => type.Kind switch
        {
            SharedTypeKind.Int16 => 5,
            SharedTypeKind.Int32 => 10,
            SharedTypeKind.Int64 => 19,
            _ => null
        };

        private static bool IsFloat(SharedType type) => type.Kind is SharedTypeKind.Float32 or SharedTypeKind.Float64;

        private static bool IntoInteger(SharedType type, PostgresTransferTargetColumn target, List<string> stops)
        {
            if (type.Kind == SharedTypeKind.Boolean)
            {
                return true;
            }
            if (WholeDigits(type) is not null)
            {
                if ((type.Kind == SharedTypeKind.Int16 ? 16 : type.Kind == SharedTypeKind.Int32 ? 32 : 64) > target.Bits)
                {
                    stops.Add($"a number is beyond {target.DataType}");
                }
                return true;
            }
            if (type.Kind != SharedTypeKind.Decimal && !IsFloat(type))
            {
                return false;
            }
            if (type.Scale != 0)
            {
                stops.Add($"a number isn't whole or is beyond {target.DataType}");
            }
            // Whole numbers of so many digits always fit.
            else if (type.Precision > target.Bits switch { 16 => 4, 32 => 9, _ => 18 })
            {
                stops.Add($"a number is beyond {target.DataType}");
            }
            return true;
        }

        private static bool IntoNumeric(SharedType type, PostgresTransferTargetColumn target, List<string> stops)
        {
            if (WholeDigits(type) is null && type.Kind != SharedTypeKind.Decimal && !IsFloat(type))
            {
                return false;
            }
            if (target.HasOddScale)
            {
                stops.Add($"{target.DataType} can't hold a number exactly");
                return true;
            }
            var after = target.Scale ?? MostPlaces;
            var before = target.Precision - after ?? MostWholeDigits;
            if (IsFloat(type))
            {
                // At most 309 digits before the point and 1,074 after it.
                stops.Add(target.Precision is null ? "a number is NaN or infinite" : "a number is NaN or infinite, or has " + Digits(before, after));
                return true;
            }
            var tooLong = type.Kind == SharedTypeKind.Decimal ? type.Precision is null || type.Precision - type.Scale > before : WholeDigits(type) > before;
            var tooFine = type.Kind == SharedTypeKind.Decimal && (type.Scale is null || type.Scale > after);
            if (tooLong || tooFine)
            {
                stops.Add("a number has " + Digits(tooLong ? before : null, tooFine ? after : null));
            }
            return true;
        }

        private static string Digits(int? before, int? after)
            => string.Join(" or ", new[]
            {
                before is null ? null : string.Create(CultureInfo.InvariantCulture, $"more than {before} digits before the point"),
                after is null ? null : string.Create(CultureInfo.InvariantCulture, $"more than {after} {(before is null ? "digits after the point" : "after it")}")
            }.Where(part => part is not null));

        // NaN, the infinities and -0 are numbers here as they are in the source.
        private static bool IntoFloat(SharedType type, bool isReal, List<string> stops)
        {
            if (IsFloat(type))
            {
                if (isReal && type.Kind == SharedTypeKind.Float64)
                {
                    stops.Add("a number is beyond real or has more digits than real keeps (about 7)");
                }
                return true;
            }
            if (WholeDigits(type) is null && type.Kind != SharedTypeKind.Decimal)
            {
                return false;
            }
            var (name, digits) = isReal ? ("real", 6) : ("double precision", 15);
            if ((WholeDigits(type) ?? type.Precision ?? int.MaxValue) > digits)
            {
                stops.Add($"a number has more digits than {name} keeps (about {(isReal ? 7 : 15)})");
            }
            return true;
        }

        private static bool IntoBoolean(SharedType type, List<string> stops)
        {
            if (WholeDigits(type) is not null || type.Kind == SharedTypeKind.Decimal || IsFloat(type))
            {
                stops.Add("a number isn't 0 or 1");
                return true;
            }
            return type.Kind == SharedTypeKind.Boolean;
        }

        private static bool FractionFits(SharedColumn source, PostgresTransferTargetColumn target, PostgresEncoding encoding, List<string> stops, List<TransferRemark> remarks)
        {
            if (new PostgresTransferColumn(source, target, encoding).CutsSeventhDigit)
            {
                remarks.Add(Loss("PostgreSQL keeps 6 digits of a second; a seventh is cut."));
            }
            else if (source.Type.FractionDigits > target.FractionDigits)
            {
                stops.Add(string.Create(CultureInfo.InvariantCulture, $"a time has more than {target.FractionDigits} digits of a second"));
            }
            return true;
        }

        // An Instant arrives as its time in UTC (PostgresTransferColumn).
        private static bool IntoTimestamp(SharedColumn source, PostgresTransferTargetColumn target, PostgresEncoding encoding, List<string> stops, List<TransferRemark> remarks)
        {
            switch (source.Type.Kind)
            {
                case SharedTypeKind.Date:
                    remarks.Add(Fact("The time of day is 00:00:00."));
                    return true;
                case SharedTypeKind.Instant:
                    remarks.Add(Loss("The target's column keeps no offset: the times are stored in UTC."));
                    return FractionFits(source, target, encoding, stops, remarks);
                case SharedTypeKind.DateTime:
                    return FractionFits(source, target, encoding, stops, remarks);
                default:
                    return false;
            }
        }

        // The most characters of a value that isn't text, all of them ASCII; null: no limit.
        private static int? WrittenLength(SharedType type)
        {
            var fraction = type.FractionDigits is > 0 and { } digits ? digits + 1 : 0;
            return type.Kind switch
            {
                SharedTypeKind.Boolean => 5,
                // Its digits and a sign.
                SharedTypeKind.Int16 or SharedTypeKind.Int32 or SharedTypeKind.Int64 => WholeDigits(type) + 1,
                // A sign, a point and the 0 before it.
                SharedTypeKind.Decimal => type.Precision + (type.Scale > 0 ? 3 : 1),
                // -1.00000075E-36 and -2.2250738585072014E-308
                SharedTypeKind.Float32 => 15,
                SharedTypeKind.Float64 => 24,
                SharedTypeKind.Date => 10,
                SharedTypeKind.Time => 8 + fraction,
                SharedTypeKind.DateTime => 19 + fraction,
                SharedTypeKind.Instant => 25 + fraction,
                SharedTypeKind.Uuid => 36,
                _ => null
            };
        }

        private static bool IntoText(SharedType type, PostgresTransferTargetColumn target, PostgresEncoding encoding, List<string> stops, List<TransferRemark> remarks)
        {
            if (type.Kind == SharedTypeKind.Binary)
            {
                return false;
            }
            if (type.Kind is SharedTypeKind.Text or SharedTypeKind.Json)
            {
                // Where a character is one: name counts bytes, and so does everything in a database without an encoding.
                var countsBytes = target.IsName || encoding.IsNone;
                if ((target.IsName ? PostgresTransferColumn.MaxNameBytes : target.MaxCharacters) is { } room
                    && (type.MaxLength is null || type.MaxLength * (countsBytes ? 4L : 1) > room))
                {
                    stops.Add(string.Create(CultureInfo.InvariantCulture, $"a text {(countsBytes ? $"takes more than {room} bytes" : $"has more than {room} characters")}"));
                }
            }
            else
            {
                remarks.Add(Fact("The values are written as text."));
                if ((target.IsName ? PostgresTransferColumn.MaxNameBytes : target.MaxCharacters) is { } room && (WrittenLength(type) is not { } length || length > room))
                {
                    stops.Add(string.Create(CultureInfo.InvariantCulture, $"a value has more than {room} characters"));
                }
            }
            if (target.IsFilledWithBlanks)
            {
                remarks.Add(Fact($"PostgreSQL fills shorter texts up with blanks, because the target's column is {target.DataType}."));
            }
            return true;
        }

        // ---- Names and remarks ----

        // Why PostgreSQL can't have a table or a column of this name; null when it can. It cuts a longer name without an error.
        private static string? InvalidName(string what, string name)
            => name.Length == 0 || !PostgresEncoding.IsText(name) ? $"The {what} name has a character that PostgreSQL doesn't take in a name, or none at all."
                : Encoding.UTF8.GetByteCount(name) > PostgresTransferColumn.MaxNameBytes ? $"The {what} name is longer than PostgreSQL's limit of {PostgresTransferColumn.MaxNameBytes} bytes."
                : what == "column" && HiddenColumns.Contains(name) ? "Every table of PostgreSQL has a hidden column of this name, so no other can have it."
                : null;

        private static TransferRemark Fact(string text) => new(TransferRemarkWeight.Fact, text);
        private static TransferRemark Loss(string text) => new(TransferRemarkWeight.Loss, text);
        private static TransferRemark Blocks(string text) => new(TransferRemarkWeight.Blocks, text);
    }
}

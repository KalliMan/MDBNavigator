using MDBNavigator.Providers.Abstractions.TableData;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;
using System.Text.RegularExpressions;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    // What a copy from another database type does on this server, worked out before anything is written.
    // Review: for the user. Columns: those that get values, in the source's order. Target: where the rows go. The last two mean
    // nothing when the review has a Blocker.
    internal sealed record SqlServerTransferPlan(TransferReview Review, IReadOnlyList<SqlServerTransferColumn> Columns, SqlServerImportTarget Target);

    // The rules and the SQL text of a copy from another database type: what a shared column becomes in a new table, and which one
    // goes into which column of an existing table. Pure, so every rule has a unit test.
    // A value is what its shared text says: a pair is allowed when the target's column gives the same text back, or refuses the
    // value. Import CSV's rules (SqlServerImportColumn) decide that for each value; StopsIf here says the same beforehand.
    internal static partial class SqlServerTransferSql
    {
        // The longest nvarchar(n) and varbinary(n).
        private const int MaxCharacters = 4000;
        private const int MaxBytes = 8000;
        private const int MaxPrecision = 38;
        // Of a decimal whose source sets no limit.
        private const int UsualScale = 10;
        // In bytes.
        private const int MaxClusteredKey = 900;
        private const int MaxNonclusteredKey = 1700;

        // ---- A new table ----

        // sameNames: two columns whose names are one name in this database.
        internal static SqlServerTransferPlan Create(SharedTable source, string schema, string table, string database, SqlServerNewTable place, (string One, string Other)? sameNames)
        {
            var remarks = new List<TransferRemark>();
            void Block(string text) => remarks.Add(new TransferRemark(TransferRemarkWeight.Blocks, text));

            if ((SqlServerTableCopySql.NameProblem(table) ?? InvalidCharacter("table", table)) is { } nameProblem)
            {
                Block(nameProblem);
            }
            else if (!place.HasSchema)
            {
                Block($"Schema {schema} does not exist in {database}.");
            }
            else if (place.IsTaken)
            {
                Block($"Something named {schema}.{table} already exists in {database}. Choose another name, or add the rows to it if it is a table.");
            }
            if (source.Columns.Count > SqlServerImportTarget.MaxColumns)
            {
                Block(string.Create(CultureInfo.InvariantCulture, $"A table can have at most {SqlServerImportTarget.MaxColumns:N0} columns in SQL Server, and this one has {source.Columns.Count:N0}."));
            }
            if (sameNames is var (one, other))
            {
                Block($"The column names {one} and {other} are the same name in {database}.");
            }

            var numbered = NumberedColumn(source);
            var columns = source.Columns.Select(column => new SqlServerTransferColumn(column, NewColumn(column, column == numbered))).ToList();
            var keyColumns = source.Key.Select(key => columns.First(column => column.Source == key)).ToList();
            var key = PrimaryKey(keyColumns, remarks);

            var lines = columns.Select(column => $"{column.Target.Quoted} {column.Target.Type}{(column.Source == numbered ? " IDENTITY(1,1)" : "")} {(column.Target.Column.IsNullable ? "NULL" : "NOT NULL")}").ToList();
            var reviews = columns.Select(column =>
            {
                var (_, stopsIf, _) = Pair(column.Source, column.Target);
                return TransferColumnReview.Of(column.Source, column.Source.Name, column.Target.Type, NewColumnRemarks(column, numbered), stopsIf);
            }).ToList();

            return new SqlServerTransferPlan(
                TransferReview.Of(source, reviews, remarks, CreateTable(schema, table, key is null ? lines : lines.Append(key))),
                columns,
                new SqlServerImportTarget(schema, table, columns.Select(column => column.Import).ToList(), null, place.HasDatabaseTriggers)
                {
                    Action = "copy",
                    NewTable = CreateTable(schema, table, lines),
                    AddPrimaryKey = key is null ? null : $"ALTER TABLE {Qualified(schema, table)} ADD {key};"
                });
        }

        private static string CreateTable(string schema, string table, IEnumerable<string> lines)
            => $"CREATE TABLE {Qualified(schema, table)}\n(\n    {string.Join(",\n    ", lines)}\n);";

        // The column that becomes an identity: a table can have only one, so the primary key's before any other. Null: there is none.
        // SQL Server moves its next number past the copied ones by itself.
        private static SharedColumn? NumberedColumn(SharedTable source)
        {
            bool CanBe(SharedColumn column) => column.IsNumbered && WhyNoIdentity(column) is null;
            return source.Key.FirstOrDefault(CanBe) ?? source.Columns.FirstOrDefault(CanBe);
        }

        // Why SQL Server can't number a new column of this kind, as the end of a sentence; null when it can.
        private static string? WhyNoIdentity(SharedColumn column)
        {
            var type = NewColumn(column, false);
            return type.Kind != SqlServerEditKind.Integer && type is not { Kind: SqlServerEditKind.Decimal, Scale: 0 } ? $"it doesn't number columns of type {type.Type}"
                : type.Column.IsNullable ? "it numbers only columns that take no NULL"
                : null;
        }

        // As the catalog would have it after CREATE TABLE.
        private static SqlServerEditColumn NewColumn(SharedColumn column, bool isIdentity)
        {
            var (typeName, maxLength, precision, scale) = NewType(column.Type);
            return new SqlServerEditColumn(new SqlServerEditColumnRow
            {
                Name = column.Name, TypeName = typeName, BaseTypeName = typeName, MaxLength = (short)maxLength, Precision = (byte)precision, Scale = (byte)scale,
                IsAnsiPadded = true, IsNullable = column.IsNullable && column.KeyPosition is null, IsIdentity = isIdentity
            });
        }

        // MaxLength in bytes, two for a character; -1: max.
        private static (string Name, int MaxLength, int Precision, int Scale) NewType(SharedType type) => type.Kind switch
        {
            SharedTypeKind.Boolean => ("bit", 1, 0, 0),
            SharedTypeKind.Int16 => ("smallint", 2, 0, 0),
            SharedTypeKind.Int32 => ("int", 4, 0, 0),
            SharedTypeKind.Int64 => ("bigint", 8, 0, 0),
            SharedTypeKind.Decimal when type.Precision is not { } => ("decimal", 0, MaxPrecision, UsualScale),
            SharedTypeKind.Decimal => ("decimal", 0, Math.Min(type.Precision!.Value, MaxPrecision), Math.Min(type.Scale!.Value, MaxPrecision)),
            SharedTypeKind.Float32 => ("real", 4, 0, 0),
            SharedTypeKind.Float64 => ("float", 8, 0, 0),
            // There is no nvarchar(0).
            SharedTypeKind.Text => ("nvarchar", type.MaxLength is <= MaxCharacters and { } characters ? Math.Max(characters, 1) * 2 : -1, 0, 0),
            SharedTypeKind.Binary => ("varbinary", type.MaxLength is <= MaxBytes and { } bytes ? Math.Max(bytes, 1) : -1, 0, 0),
            SharedTypeKind.Date => ("date", 3, 0, 0),
            SharedTypeKind.Time => ("time", 0, 0, type.FractionDigits!.Value),
            SharedTypeKind.DateTime => ("datetime2", 0, 0, type.FractionDigits!.Value),
            SharedTypeKind.Instant => ("datetimeoffset", 0, 0, type.FractionDigits!.Value),
            SharedTypeKind.Uuid => ("uniqueidentifier", 16, 0, 0),
            // Also where the server has a json type (SQL Server 2025): this keeps the text as it is, and Import CSV and the copy
            // within one type don't write json either.
            SharedTypeKind.Json => ("nvarchar", -1, 0, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown shared type.")
        };

        // numbered: the table's identity column.
        private static IEnumerable<TransferRemark> NewColumnRemarks(SqlServerTransferColumn column, SharedColumn? numbered)
        {
            var type = column.Source.Type;
            if (InvalidName(column.Source.Name) is { } problem)
            {
                yield return new TransferRemark(TransferRemarkWeight.Blocks, problem);
            }
            if (type.Kind == SharedTypeKind.Decimal && type.Precision is null)
            {
                yield return Fact("The source sets no limit to the digits. SQL Server needs one: 28 before the point and 10 after it.");
            }
            if (type is { Kind: SharedTypeKind.Decimal, Precision: > MaxPrecision })
            {
                yield return Fact("A decimal has at most 38 digits in SQL Server.");
            }
            if (type is { Kind: SharedTypeKind.Text, MaxLength: > MaxCharacters })
            {
                yield return Loss(string.Create(CultureInfo.InvariantCulture, $"The limit of {type.MaxLength} characters is not kept: nvarchar has none above {MaxCharacters}."));
            }
            if (type is { Kind: SharedTypeKind.Binary, MaxLength: > MaxBytes })
            {
                yield return Loss(string.Create(CultureInfo.InvariantCulture, $"The limit of {type.MaxLength} bytes is not kept: varbinary has none above {MaxBytes}."));
            }
            if (type.Kind == SharedTypeKind.Json)
            {
                yield return Fact("JSON is stored as text, character by character. SQL Server doesn't check later values.");
            }
            if (column.Source == numbered)
            {
                yield return Fact("SQL Server numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands.");
            }
            else if (column.Source.IsNumbered)
            {
                yield return Loss($"The new column is a plain number, and SQL Server won't number new rows by itself: {WhyNoIdentity(column.Source) ?? $"it numbers only one column of a table, and that is {numbered!.Name}"}.");
            }
        }

        // The line of the key in CREATE TABLE, or null when there is none to make. columns: in the key's order.
        private static string? PrimaryKey(IReadOnlyList<SqlServerTransferColumn> columns, List<TransferRemark> remarks)
        {
            if (columns.Count == 0)
            {
                return null;
            }
            if (columns.FirstOrDefault(column => KeyBytes(column.Target) is null) is { } unlimited)
            {
                remarks.Add(Loss($"The new table gets no primary key: column {unlimited.Source.Name} of the key is {unlimited.Target.Type}, which SQL Server doesn't take in a key."));
                return null;
            }
            // By the longest values that the types allow. SQL Server would make a wider key, with a warning, and then fail at the
            // first row that is too long: later, for a row of the user's.
            var bytes = columns.Sum(column => KeyBytes(column.Target)!.Value);
            if (bytes > MaxNonclusteredKey)
            {
                remarks.Add(Loss(string.Create(CultureInfo.InvariantCulture, $"The new table gets no primary key: its values can take {bytes:N0} bytes, and SQL Server's keys end at {MaxNonclusteredKey:N0}.")));
                return null;
            }
            if (bytes > MaxClusteredKey)
            {
                remarks.Add(Fact(string.Create(CultureInfo.InvariantCulture, $"The primary key is nonclustered: its values can take {bytes:N0} bytes, and a clustered key ends at {MaxClusteredKey:N0}.")));
            }
            if (columns.Any(column => column.Target.Kind == SqlServerEditKind.UnicodeText))
            {
                remarks.Add(Fact("In a key SQL Server compares texts by the database's collation and without the blanks at the end. When two keys of the source are the same there, as \"a\" and \"A\" often are, the copy fails."));
            }
            if (columns.Any(column => column.Target.Kind == SqlServerEditKind.Bytes))
            {
                remarks.Add(Fact("In a key SQL Server compares bytes without the zero bytes at the end. When two keys of the source are the same there, the copy fails."));
            }
            return $"PRIMARY KEY {(bytes > MaxClusteredKey ? "NONCLUSTERED" : "CLUSTERED")} ({string.Join(", ", columns.Select(column => column.Target.Quoted))})";
        }

        // The most bytes that a value takes in a key; null for a type that no key takes. For the types of NewType.
        internal static int? KeyBytes(SqlServerEditColumn column) => column.BaseType switch
        {
            "decimal" => column.Precision switch { <= 9 => 5, <= 19 => 9, <= 28 => 13, _ => 17 },
            "time" => column.Scale switch { <= 2 => 3, <= 4 => 4, _ => 5 },
            "datetime2" => column.Scale switch { <= 2 => 6, <= 4 => 7, _ => 8 },
            "datetimeoffset" => column.Scale switch { <= 2 => 8, <= 4 => 9, _ => 10 },
            _ => column.MaxBytes < 0 ? null : column.MaxBytes
        };

        // ---- An existing table ----

        // defaults: the default of each column that has one, as the catalog writes it.
        internal static SqlServerTransferPlan Append(SharedTable source, SqlServerEditTable target, IReadOnlyDictionary<string, string> defaults)
        {
            var remarks = new List<TransferRemark>();
            if (target.HasInsteadOfTriggers)
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Blocks,
                    "The target has a trigger that runs instead of an INSERT and decides what is stored, so a copy couldn't say which rows are there."));
            }
            else if (target.HasTriggers)
            {
                remarks.Add(Fact("The target has triggers. Those for new rows run, and may change or remove the copied rows or add others."));
            }

            var columns = new List<SqlServerTransferColumn>();
            var reviews = new List<TransferColumnReview>();
            foreach (var column in source.Columns)
            {
                if (SqlServerTableCopySql.Match(column.Name, source.Columns, target.Columns, c => c.Name, c => c.Name) is not { } match)
                {
                    reviews.Add(TransferColumnReview.Skipped(column));
                }
                // timestamp is rowversion's name in the catalog.
                else if (match.Column.ReadOnly == ColumnReadOnlyReason.Generated || match.BaseType == "timestamp")
                {
                    reviews.Add(TransferColumnReview.NotWritten(column, "SQL Server fills the target's column itself"));
                }
                else
                {
                    var (never, stopsIf, remarksOfPair) = Pair(column, match);
                    // Written numbers don't move a sequence, unlike an identity.
                    if (defaults.TryGetValue(match.Name, out var value) && NextValue().IsMatch(value))
                    {
                        remarksOfPair = [.. remarksOfPair, Loss("The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken.")];
                    }
                    reviews.Add(TransferColumnReview.Of(column, match.Name, match.Column.DataTypeName,
                        never is null ? remarksOfPair : [new TransferRemark(TransferRemarkWeight.Blocks, never)], stopsIf));
                    columns.Add(new SqlServerTransferColumn(column, match));
                }
            }
            foreach (var missing in target.Columns.Where(column => !column.Column.IsNullable && !column.Column.HasDefault && columns.All(written => written.Target != column)))
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Blocks,
                    $"Column {missing.Name} of the target takes no NULL and has no default, and no column of the source goes into it."));
            }
            return new SqlServerTransferPlan(TransferReview.Of(source, reviews, remarks, null), columns,
                new SqlServerImportTarget(target.Schema, target.Name, columns.Select(column => column.Import).ToList(), target) { Action = "copy" });
        }

        // Exactly the next number of a sequence, as SQL Server writes the default: (NEXT VALUE FOR [dbo].[s]). A sequence of another
        // database can't be a default.
        [GeneratedRegex(@"^\(NEXT VALUE FOR (?:\[(?:[^\]]|\]\])+\]\.)?\[(?:[^\]]|\]\])+\]\)\z")]
        private static partial Regex NextValue();

        // ---- One column into another ----

        // Never: why none of the source's values can go into the target's column, as a sentence. Otherwise StopsIf (as
        // TransferColumnReview has it) and what the user should know.
        internal static (string? Never, string? StopsIf, IReadOnlyList<TransferRemark> Remarks) Pair(SharedColumn source, SqlServerEditColumn target)
        {
            var type = source.Type;
            if (target.Kind == SqlServerEditKind.Encrypted)
            {
                return Never("The target's column is encrypted (Always Encrypted), and the app doesn't have its key.");
            }
            if (target.HasXmlSchema)
            {
                return Never("The target's column has an XML schema, and SQL Server rewrites values by it.");
            }

            var stops = new List<string>();
            var remarks = new List<TransferRemark>();
            var fits = target.Kind switch
            {
                SqlServerEditKind.Integer => IntoInteger(type, target, stops),
                SqlServerEditKind.Decimal => IntoDecimal(type, target.Precision - target.Scale, target.Scale, stops),
                SqlServerEditKind.Money => IntoMoney(type, target, stops),
                SqlServerEditKind.Float or SqlServerEditKind.Real => IntoFloat(type, target.Kind == SqlServerEditKind.Real, stops),
                SqlServerEditKind.Bit => IntoBit(type, stops),
                SqlServerEditKind.Date => type.Kind == SharedTypeKind.Date,
                SqlServerEditKind.Time => type.Kind == SharedTypeKind.Time && Fraction(type, target, stops),
                SqlServerEditKind.DateTime or SqlServerEditKind.SmallDateTime or SqlServerEditKind.DateTime2 => IntoDateTime(type, target, stops, remarks),
                SqlServerEditKind.DateTimeOffset => type.Kind == SharedTypeKind.Instant && Fraction(type, target, stops),
                SqlServerEditKind.Guid => type.Kind == SharedTypeKind.Uuid,
                SqlServerEditKind.UnicodeText or SqlServerEditKind.AnsiText => IntoText(type, target, stops, remarks),
                SqlServerEditKind.Xml => false,
                SqlServerEditKind.Bytes => IntoBytes(type, target, stops),
                _ => false
            };
            if (!fits && type.Kind == SharedTypeKind.Text)
            {
                if (target.Kind == SqlServerEditKind.Xml)
                {
                    fits = true;
                    stops.Add("a text isn't well-formed XML");
                    remarks.Add(Loss("SQL Server keeps what the XML says, not its exact characters: an XML declaration, for example, is dropped."));
                }
                else if (WrittenAs(target.Kind) is not null)
                {
                    fits = true;
                    stops.Add($"a text isn't exactly how a value of {target.Type} is written");
                }
            }
            if (IsFloat(type) && target.Kind is SqlServerEditKind.Integer or SqlServerEditKind.Decimal or SqlServerEditKind.Money)
            {
                remarks.Add(Fact("A negative zero (-0) is stored as 0."));
            }
            if (!fits)
            {
                return Never($"Its values can't go into the target's column, which is {target.Column.DataTypeName}.");
            }
            if (source.IsNullable && !target.Column.IsNullable)
            {
                stops.Add("a value is NULL");
            }
            return (null, stops.Count == 0 ? null : string.Join(", or if ", stops), remarks);
        }

        private static (string? Never, string? StopsIf, IReadOnlyList<TransferRemark> Remarks) Never(string why) => (why, null, []);

        // The shared type whose text a value of the target's type has: a text that is exactly that goes into the column. Null: no
        // text does, or (text and xml) every one may.
        internal static SharedType? WrittenAs(SqlServerEditKind kind) => kind switch
        {
            SqlServerEditKind.Integer => SharedType.Int64,
            SqlServerEditKind.Decimal or SqlServerEditKind.Money => SharedType.Decimal(),
            SqlServerEditKind.Float => SharedType.Float64,
            SqlServerEditKind.Real => SharedType.Float32,
            SqlServerEditKind.Bit => SharedType.Boolean,
            SqlServerEditKind.Date => SharedType.Date,
            SqlServerEditKind.Time => SharedType.Time(SharedType.MaxFractionDigits),
            SqlServerEditKind.DateTime or SqlServerEditKind.SmallDateTime or SqlServerEditKind.DateTime2 => SharedType.DateTime(SharedType.MaxFractionDigits),
            SqlServerEditKind.DateTimeOffset => SharedType.Instant(SharedType.MaxFractionDigits),
            SqlServerEditKind.Guid => SharedType.Uuid,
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

        private static bool IntoInteger(SharedType type, SqlServerEditColumn target, List<string> stops)
        {
            if (type.Kind == SharedTypeKind.Boolean)
            {
                return true;
            }
            // Whole numbers of so many digits always fit, and of so many shared bits.
            var (safeDigits, bits) = target.BaseType switch { "tinyint" => (0, 0), "smallint" => (4, 16), "int" => (9, 32), _ => (18, 64) };
            if (WholeDigits(type) is not null)
            {
                if ((type.Kind == SharedTypeKind.Int16 ? 16 : type.Kind == SharedTypeKind.Int32 ? 32 : 64) > bits)
                {
                    stops.Add($"a number is beyond {target.BaseType}");
                }
                return true;
            }
            if (type.Kind != SharedTypeKind.Decimal && !IsFloat(type))
            {
                return false;
            }
            if (type.Scale != 0)
            {
                stops.Add($"a number isn't whole or is beyond {target.BaseType}");
            }
            else if (type.Precision > safeDigits)
            {
                stops.Add($"a number is beyond {target.BaseType}");
            }
            return true;
        }

        // before, after: the digits that the target has before and after the point.
        private static bool IntoDecimal(SharedType type, int before, int after, List<string> stops)
        {
            if (IsFloat(type))
            {
                stops.Add("a number is NaN or infinite, or has " + Digits(before, after));
                return true;
            }
            if (WholeDigits(type) is { } digits)
            {
                if (digits > before)
                {
                    stops.Add("a number has " + Digits(before, null));
                }
                return true;
            }
            if (type.Kind != SharedTypeKind.Decimal)
            {
                return false;
            }
            var tooLong = type.Precision is null || type.Precision - type.Scale > before;
            var tooFine = type.Scale is null || type.Scale > after;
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

        // money and smallmoney are whole numbers of 64 and 32 bits, counted in ten-thousandths: 14 and 5 digits always fit.
        private static bool IntoMoney(SharedType type, SqlServerEditColumn target, List<string> stops)
        {
            var before = target.BaseType == "money" ? 14 : 5;
            var clauses = new List<string>();
            if (!IntoDecimal(type, before, 4, clauses))
            {
                return false;
            }
            if (clauses.Count > 0)
            {
                stops.Add(WholeDigits(type) is not null || type.Scale <= 4 ? $"a number is beyond {target.BaseType}"
                    : $"a number is beyond {target.BaseType} or has more than 4 digits after the point");
            }
            return true;
        }

        private static bool IntoFloat(SharedType type, bool isReal, List<string> stops)
        {
            var (name, digits) = isReal ? ("real", 6) : ("float", 15);
            switch (type.Kind)
            {
                case SharedTypeKind.Float32:
                    stops.Add(isReal ? "a number is NaN, infinite or closer to zero than 1.2E-38" : "a number is NaN or infinite");
                    return true;
                case SharedTypeKind.Float64:
                    stops.Add(isReal ? "a number is NaN, infinite or beyond real, or has more digits than real keeps (about 7)"
                        : "a number is NaN, infinite or closer to zero than 2.3E-308");
                    return true;
                case SharedTypeKind.Int16 or SharedTypeKind.Int32 or SharedTypeKind.Int64 or SharedTypeKind.Decimal:
                    if ((WholeDigits(type) ?? type.Precision ?? int.MaxValue) > digits)
                    {
                        stops.Add($"a number has more digits than {name} keeps (about {(isReal ? 7 : 15)})");
                    }
                    return true;
                default:
                    return false;
            }
        }

        private static bool IntoBit(SharedType type, List<string> stops)
        {
            if (WholeDigits(type) is not null || type.Kind == SharedTypeKind.Decimal || IsFloat(type))
            {
                stops.Add("a number isn't 0 or 1");
                return true;
            }
            return type.Kind == SharedTypeKind.Boolean;
        }

        private static bool Fraction(SharedType type, SqlServerEditColumn target, List<string> stops)
        {
            if (type.FractionDigits > target.Scale)
            {
                stops.Add(string.Create(CultureInfo.InvariantCulture, $"a time has more than {target.Scale} digits of a second"));
            }
            return true;
        }

        // An Instant arrives as its time in UTC (SqlServerTransferColumn), and from there on it is a DateTime like any other.
        private static bool IntoDateTime(SharedType type, SqlServerEditColumn target, List<string> stops, List<TransferRemark> remarks)
        {
            if (type.Kind is not (SharedTypeKind.Date or SharedTypeKind.DateTime or SharedTypeKind.Instant))
            {
                return false;
            }
            if (type.Kind == SharedTypeKind.Instant)
            {
                remarks.Add(Loss("The target's column keeps no offset: the times are stored in UTC."));
            }
            var hasTime = type.Kind != SharedTypeKind.Date;
            if (!hasTime)
            {
                remarks.Add(Fact("The time of day is 00:00:00."));
            }
            switch (target.Kind)
            {
                case SqlServerEditKind.DateTime:
                    stops.Add("a date is before 1753");
                    if (type.FractionDigits > 0)
                    {
                        stops.Add("a time isn't one of datetime's steps, which end in .000, .003 or .007 seconds");
                    }
                    return true;
                case SqlServerEditKind.SmallDateTime:
                    stops.Add("a date isn't from 1900-01-01 to 2079-06-06");
                    if (hasTime)
                    {
                        stops.Add("a time has seconds");
                    }
                    return true;
                default:
                    return !hasTime || Fraction(type, target, stops);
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

        private static bool IntoText(SharedType type, SqlServerEditColumn target, List<string> stops, List<TransferRemark> remarks)
        {
            if (type.Kind == SharedTypeKind.Binary)
            {
                return false;
            }
            var isUnicode = target.Kind == SqlServerEditKind.UnicodeText;
            // In characters of two bytes, or in bytes.
            int? room = target.BaseType is "ntext" or "text" || target.MaxBytes < 0 ? null : isUnicode ? target.MaxBytes / 2 : target.MaxBytes;
            if (type.Kind is SharedTypeKind.Text or SharedTypeKind.Json)
            {
                if (isUnicode)
                {
                    // At worst every character is one outside the BMP, which takes two.
                    if (room is not null && (type.MaxLength is null || type.MaxLength * 2L > room))
                    {
                        stops.Add(string.Create(CultureInfo.InvariantCulture, $"a text is longer than {room}, where an emoji counts as two"));
                    }
                }
                else
                {
                    if (target.Collation?.EndsWith("_UTF8", StringComparison.OrdinalIgnoreCase) != true)
                    {
                        stops.Add($"a text has a character that the column's character set lacks (collation {target.Collation})");
                    }
                    // Four bytes are the most a character takes, in UTF-8.
                    if (room is not null && (type.MaxLength is null || type.MaxLength * 4L > room))
                    {
                        stops.Add(string.Create(CultureInfo.InvariantCulture, $"a text takes more than {room} bytes"));
                    }
                    if (!target.KeepsTrailingBlanks)
                    {
                        stops.Add("a text ends with a blank, which the column cuts off");
                    }
                }
            }
            else
            {
                remarks.Add(Fact("The values are written as text."));
                if (room is not null && (WrittenLength(type) is not { } length || length > room))
                {
                    stops.Add(string.Create(CultureInfo.InvariantCulture, $"a value has more than {room} characters"));
                }
            }
            if (target.BaseType is "char" or "nchar")
            {
                remarks.Add(Fact($"SQL Server fills shorter texts up with blanks, because the target's column is {target.Column.DataTypeName}."));
            }
            return true;
        }

        private static bool IntoBytes(SharedType type, SqlServerEditColumn target, List<string> stops)
        {
            if (type.Kind != SharedTypeKind.Binary)
            {
                return false;
            }
            if (target.BaseType == "binary")
            {
                stops.Add(string.Create(CultureInfo.InvariantCulture, $"a value doesn't have exactly {target.MaxBytes} bytes"));
            }
            else if (target.BaseType != "image" && target.MaxBytes >= 0 && (type.MaxLength is null || type.MaxLength > target.MaxBytes))
            {
                stops.Add(string.Create(CultureInfo.InvariantCulture, $"a value has more than {target.MaxBytes} bytes"));
            }
            if (!target.KeepsTrailingBlanks)
            {
                stops.Add("a value ends with a zero byte, which the column cuts off");
            }
            return true;
        }

        // ---- Names and remarks ----

        // Why SQL Server can't have a column of this name; null when it can.
        private static string? InvalidName(string name)
            => name.Length > SqlServerTableCopySql.MaxNameLength ? $"The name is longer than SQL Server's limit of {SqlServerTableCopySql.MaxNameLength} characters."
                : InvalidCharacter("column", name);

        // The two characters that SQL Server takes in no name (tried with all of the BMP).
        private static string? InvalidCharacter(string what, string name)
            => name.Contains((char)0) || name.Contains((char)0xFFFF) ? $"The {what} name has a character that SQL Server doesn't take in a name." : null;

        private static TransferRemark Fact(string text) => new(TransferRemarkWeight.Fact, text);
        private static TransferRemark Loss(string text) => new(TransferRemarkWeight.Loss, text);
    }
}

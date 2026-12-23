using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // What the server says about a table that is to be made. IsUtf8: the database's own character set is utf8mb4. NameProblem: why
    // the table can't have its name, or null. MaxPacket: max_allowed_packet.
    internal sealed record MySqlTransferPlace(string Database, bool IsUtf8, string? NameProblem, long MaxPacket);

    // What a copy from another database type does on this server, worked out before anything is written.
    // Review: for the user. Columns: those that get values, in the source's order. CreateTable: the statement that makes the table
    // under the name it is given, null for an existing one. Filled: what an existing table fills itself, null for a new one. All but
    // Review mean nothing when that has a Blocker.
    internal sealed record MySqlTransferPlan(TransferReview Review, IReadOnlyList<MySqlTransferColumn> Columns, Func<string, string>? CreateTable, MySqlFilledColumns? Filled);

    // The rules and the SQL text of a copy from another database type: what a shared column becomes in a new table, and which one
    // goes into which column of an existing table. Pure, so every rule has a unit test.
    // A value is what its shared text says: a pair is allowed when the target's column gives the same text back, or refuses the
    // value, or when a remark says what it changes. MySqlTransferColumn decides that for each value; StopsIf here says the same
    // beforehand. The words are those of the other two writing halves wherever the facts are the same.
    internal static class MySqlTransferSql
    {
        private const int MaxNameLength = 64;

        // Of the 255 that a file's name can have, .ibd takes four.
        private const int MaxFileNameLength = 251;

        // The most characters of a varchar in utf8mb4 and the most bytes of a varbinary: with them alone a row is at its limit.
        private const int MaxCharacters = 16_383;
        private const int MaxBytes = 65_532;

        private const int MaxPrecision = 65;
        private const int MaxScale = 30;

        // Of a key: InnoDB's, with its usual pages of 16 KB.
        private const int MaxKeyBytes = 3_072;
        private const int MaxKeyColumns = 16;

        // Of a row with all its columns at their longest, and of the part that InnoDB keeps in the page (FitRows).
        private const int MaxRowBytes = 65_535;
        private const int MaxPageBytes = 8_125;

        // InnoDB has columns of its own with these names.
        private static readonly IReadOnlySet<string> InnoDbColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DB_ROW_ID", "DB_TRX_ID", "DB_ROLL_PTR", "FTS_DOC_ID" };

        // ---- A new table ----

        internal static MySqlTransferPlan Create(SharedTable source, string schema, string table, MySqlTransferPlace place, MySqlServerInfo server)
        {
            var remarks = new List<TransferRemark>();
            if (!string.Equals(schema, place.Database, StringComparison.OrdinalIgnoreCase))
            {
                remarks.Add(Blocks("For MySQL and MariaDB the schema is the database: the two must be the same."));
            }
            if (InvalidName("table", table, server) is { } nameProblem)
            {
                remarks.Add(Blocks(nameProblem));
            }
            else if (place.NameProblem is { } taken)
            {
                remarks.Add(Blocks(taken));
            }
            if (source.Columns.Count > MySqlTableImportSql.MaxColumns)
            {
                remarks.Add(Blocks(string.Create(CultureInfo.InvariantCulture, $"A table can have at most {MySqlTableImportSql.MaxColumns:N0} columns in {server.Name}, and this one has {source.Columns.Count:N0}.")));
            }
            // The servers compare the names without case.
            foreach (var same in source.Columns.GroupBy(column => column.Name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
            {
                remarks.Add(Blocks($"The column names {same.First().Name} and {same.Last().Name} are the same name in {place.Database}."));
            }

            var types = source.Columns.Select(column => NewType(column, server)).ToList();
            var key = Key(source, types, server, remarks);
            FitRows(source, types, key, server);
            if (PageBytes(source, types, key.Count > 0, type => PageCost(type, server)) is var bytes && bytes > MaxPageBytes)
            {
                remarks.Add(Blocks(string.Create(CultureInfo.InvariantCulture, $"The columns are too many for one table of {server.Name}: with all of them a row can need {bytes:N0} bytes in its page, and there is room for {MaxPageBytes:N0}.")));
            }

            var columns = source.Columns.Select((column, i) => new MySqlTransferColumn(column, NewColumn(column, types[i], server, column.IsNumbered && WhyNoAutoIncrement(i, types, key) is null), server)).ToList();
            if (key.Any(i => columns[i].CutsSeventhDigit))
            {
                remarks.Add(Fact("When two keys of the source differ only in the seventh digit of a second, the copy fails."));
            }
            if (key.Any(i => types[i].Is("varchar")))
            {
                remarks.Add(Fact($"In a key {server.Name} compares texts by the table's collation, and some leave out the blanks at the end. When two keys of the source are the same there, as \"a\" and \"A\" often are, the copy fails."));
            }
            if (LongRows(columns, place.MaxPacket) is { } longRows)
            {
                remarks.Add(longRows);
            }

            var reviews = columns.Select((column, i) =>
            {
                var (_, stopsIf, remarksOfPair) = Pair(column.Source, column.Target, server);
                IEnumerable<TransferRemark> name = InvalidName("column", column.Source.Name, server) is { } problem ? [Blocks(problem)] : [];
                return TransferColumnReview.Of(column.Source, column.Source.Name, types[i].Text, [.. name, .. NewColumnRemarks(column.Source, types[i], server),
                    .. column.Source.IsNumbered ? [Numbering(WhyNoAutoIncrement(i, types, key), server)] : Array.Empty<TransferRemark>(), .. remarksOfPair], stopsIf);
            }).ToList();

            var lines = columns.Select((column, i) => $"{Quote(column.Source.Name)} {types[i].Text}{(column.Target.IsNullable ? "" : " NOT NULL")}{(column.Target.Edit.IsAutoIncrement ? " AUTO_INCREMENT" : "")}").ToList();
            if (key.Count > 0)
            {
                lines.Add($"PRIMARY KEY ({string.Join(", ", key.Select(i => Quote(source.Columns[i].Name)))})");
            }
            // As an import makes it (MySqlTableImportSql.CreateTable). The key is made with the table: a server can ask for one
            // (sql_require_primary_key), and to add it later InnoDB would write the whole table again.
            string CreateTable(string name) => $"CREATE TABLE {Quote(name)} (\n    {string.Join(",\n    ", lines)}\n) ENGINE=InnoDB{(place.IsUtf8 ? "" : " DEFAULT CHARACTER SET utf8mb4")};";
            return new MySqlTransferPlan(TransferReview.Of(source, reviews, remarks, CreateTable(table)), columns, CreateTable, null);
        }

        // A type of a new column: varchar(20) is ("varchar", 20). Bytes: the most that a value takes, without its length.
        // Null for a type that has no limit of its own (longtext, longblob, json).
        private sealed record ColumnType(string Text, string Name, long? Bytes)
        {
            internal bool Is(string name) => Name == name;
            // Whether its values have different lengths. A char of utf8mb4 is one too.
            internal bool IsVariable => Bytes is null || Name is "varchar" or "varbinary" or "char";
        }

        private static readonly ColumnType LongText = new("longtext", "longtext", null);
        private static readonly ColumnType LongBlob = new("longblob", "longblob", null);

        private static ColumnType NewType(SharedColumn column, MySqlServerInfo server)
        {
            var type = column.Type;
            var fraction = Math.Min(type.FractionDigits ?? 0, MySqlTransferColumn.MostFractionDigits);
            ColumnType Timed(string name, int bytes) => new(fraction == 0 ? name : string.Create(CultureInfo.InvariantCulture, $"{name}({fraction})"), name, bytes + (fraction + 1) / 2);
            ColumnType Sized(string name, int size, int bytes) => new(string.Create(CultureInfo.InvariantCulture, $"{name}({size})"), name, (long)size * bytes);
            // There is a varchar(0), but not in a key.
            var length = Math.Max(type.MaxLength ?? int.MaxValue, 1);
            return type.Kind switch
            {
                SharedTypeKind.Boolean => new("tinyint(1)", "tinyint", 1),
                SharedTypeKind.Int16 => new("smallint", "smallint", 2),
                SharedTypeKind.Int32 => new("int", "int", 4),
                SharedTypeKind.Int64 => new("bigint", "bigint", 8),
                SharedTypeKind.Decimal => NewDecimal(type),
                SharedTypeKind.Float32 => new("float", "float", 4),
                SharedTypeKind.Float64 => new("double", "double", 8),
                SharedTypeKind.Text => length > MaxCharacters ? LongText : Sized("varchar", length, 4),
                SharedTypeKind.Binary => length > MaxBytes ? LongBlob : Sized("varbinary", length, 1),
                SharedTypeKind.Date => new("date", "date", 3),
                SharedTypeKind.Time => Timed("time", 3),
                SharedTypeKind.DateTime or SharedTypeKind.Instant => Timed("datetime", 5),
                SharedTypeKind.Uuid => server.IsMariaDb ? new("uuid", "uuid", 16) : Sized("char", 36, 4),
                SharedTypeKind.Json => new("json", "json", null),
                _ => throw new ArgumentOutOfRangeException(nameof(column), type, "Unknown shared type.")
            };
        }

        private static ColumnType NewDecimal(SharedType type)
        {
            var scale = Math.Min(type.Scale ?? MaxScale, MaxScale);
            var before = Math.Min(type.Precision - type.Scale ?? MaxPrecision, MaxPrecision - scale);
            // decimal(0,0) can't come out of it: a precision is at least 1, and so is one of the two parts.
            // Nine digits take four bytes, and what is left of them one byte for two.
            static int Bytes(int digits) => digits / 9 * 4 + (digits % 9 + 1) / 2;
            return new(string.Create(CultureInfo.InvariantCulture, $"decimal({before + scale},{scale})"), "decimal", Bytes(before) + Bytes(scale));
        }

        // The columns of the new table's key, as places in types. Empty: the source has none, or this server can't make it, which a
        // remark says.
        private static IReadOnlyList<int> Key(SharedTable source, IReadOnlyList<ColumnType> types, MySqlServerInfo server, List<TransferRemark> remarks)
        {
            var key = source.Key.Select(column => source.Columns.ToList().IndexOf(column)).ToList();
            var bytes = key.Sum(i => types[i].Bytes ?? 0);
            var problem = key.Any(i => types[i].Bytes is null) && key.First(i => types[i].Bytes is null) is var i
                    ? $"column {source.Columns[i].Name} of the key is {types[i].Text}, which {server.Name} doesn't take in a key"
                : key.Count > MaxKeyColumns ? $"it has {key.Count} columns, and {server.Name}'s keys end at {MaxKeyColumns}"
                : bytes > MaxKeyBytes ? string.Create(CultureInfo.InvariantCulture, $"its values can take {bytes:N0} bytes, and {server.Name}'s keys end at {MaxKeyBytes:N0}")
                : null;
            if (problem is null)
            {
                return key;
            }
            remarks.Add(Loss($"The new table gets no primary key: {problem}."));
            return [];
        }

        // Makes varchar and varbinary columns longtext and longblob until a row fits, the one first that helps most. Not those of the
        // key. Two limits (measured on MySQL 8.4 and MariaDB 11.8):
        // - 65,535 bytes for a row with every value at its longest, where a text or blob counts for little.
        // - half a page for what InnoDB keeps of a row in the page. A column of up to 255 bytes stays there whole, a longer one goes out.
        //   MariaDB's CREATE TABLE counts so too, with 21 bytes for a long one. MySQL's counts at most 41 for either, and refuses the
        //   first row that is too long for the page: so what counts here is FullCost, not what its CREATE TABLE lets through.
        private static void FitRows(SharedTable source, List<ColumnType> types, IReadOnlyList<int> key, MySqlServerInfo server)
        {
            void Fit(Func<long> total, long most, Func<ColumnType, long> cost)
            {
                while (total() > most)
                {
                    var best = Enumerable.Range(0, types.Count).Where(i => types[i].Name is "varchar" or "varbinary" && !key.Contains(i))
                        .Select(i => (Index: i, Saves: cost(types[i]) - cost(Long(types[i])))).Where(column => column.Saves > 0).ToList();
                    if (best.Count == 0)
                    {
                        return;
                    }
                    var index = best.MaxBy(column => column.Saves).Index;
                    types[index] = Long(types[index]);
                }
            }
            Fit(() => types.Sum(RowCost) + NullBytes(source, key), MaxRowBytes, RowCost);
            Fit(() => PageBytes(source, types, key.Count > 0, type => FullCost(type, server)), MaxPageBytes, type => FullCost(type, server));
        }

        private static ColumnType Long(ColumnType type) => type.Is("varbinary") ? LongBlob : LongText;

        // One bit for each column that takes NULL; one is always used.
        private static int NullBytes(SharedTable source, IReadOnlyList<int> key) => (source.Columns.Where((column, i) => column.IsNullable && !key.Contains(i)).Count() + 8) / 8;

        // A long type's own part: where the value is, and its length.
        private static long RowCost(ColumnType type) => type.Bytes is not { } bytes ? 12 : bytes + (type.Name is "varchar" or "varbinary" ? (bytes > 255 ? 2 : 1) : 0);

        private static long PageCost(ColumnType type, MySqlServerInfo server) => !type.IsVariable ? type.Bytes!.Value
            : server.IsMariaDb ? (type.Bytes is <= 255 and { } bytes ? bytes + 1 : 21)
            : Math.Min(type.Bytes ?? 40, 40) + 1;

        private static long FullCost(ColumnType type, MySqlServerInfo server) => type is { Name: "varchar" or "varbinary", Bytes: <= 255 and { } bytes } ? bytes + 1 : PageCost(type, server);

        // With InnoDB's own: a header, and in the row a transaction and an undo pointer, and a number for it when it has no key.
        private static long PageBytes(SharedTable source, IReadOnlyList<ColumnType> types, bool hasKey, Func<ColumnType, long> cost)
            => 5 + (source.Columns.Count(column => column.IsNullable) + 7) / 8 + (hasKey ? 13 : 19) + types.Sum(cost);

        // Why these servers can't number a new column, as the end of a sentence; null when they can. InnoDB wants a key that begins with
        // it, and a new table has only the primary key. So at most one column can be it, which is their other rule, and one that takes
        // no NULL. The server moves the next number past the copied ones by itself; a 0 stays a 0 by the session's sql_mode.
        private static string? WhyNoAutoIncrement(int column, IReadOnlyList<ColumnType> types, IReadOnlyList<int> key)
            => types[column].Name is not ("smallint" or "int" or "bigint") ? $"it doesn't number columns of type {types[column].Text}"
                : key.Count == 0 || key[0] != column ? "it numbers only a column that comes first in a key"
                : null;

        // whyNot: of WhyNoAutoIncrement.
        private static TransferRemark Numbering(string? whyNot, MySqlServerInfo server)
            => whyNot is null ? Fact($"{server.Name} numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands.")
                : Loss($"The new column is a plain number, and {server.Name} won't number new rows by itself: {whyNot}.");

        // As the catalog would have it after CREATE TABLE.
        private static MySqlCopyColumn NewColumn(SharedColumn column, ColumnType type, MySqlServerInfo server, bool isAutoIncrement)
        {
            // MariaDB's json is a longtext with a check.
            var isJsonText = server.IsMariaDb && type.Is("json");
            var isText = type.Name is "varchar" or "char" or "longtext" || isJsonText;
            return new MySqlCopyColumn(new MySqlEditColumnRow
            {
                Name = column.Name,
                DataType = isJsonText ? "longtext" : type.Name,
                ColumnType = type.Text,
                CharacterSet = isText ? "utf8mb4" : null,
                IsNullable = column.IsNullable && column.KeyPosition is null,
                Extra = isAutoIncrement ? "auto_increment" : "",
                NumericScale = type.Is("decimal") ? Math.Min(column.Type.Scale ?? MaxScale, MaxScale) : null,
                DateTimePrecision = column.Type.FractionDigits is { } digits ? Math.Min(digits, MySqlTransferColumn.MostFractionDigits) : null,
                MaxLength = type.Name is "varchar" or "char" ? type.Bytes / 4 : type.Bytes,
                OctetLength = type.Bytes
            }, server.IsMariaDb, new MySqlColumnDefinition { Name = column.Name, IsJson = isJsonText });
        }

        // What the pair's own remarks don't say.
        private static IEnumerable<TransferRemark> NewColumnRemarks(SharedColumn column, ColumnType becomes, MySqlServerInfo server)
        {
            var type = column.Type;
            if (type is { Kind: SharedTypeKind.Decimal, Precision: null })
            {
                yield return Fact($"The source sets no limit to the digits. {server.Name} needs one: {MaxPrecision - MaxScale} before the point and {MaxScale} after it.");
            }
            else if (type is { Kind: SharedTypeKind.Decimal } && (type.Precision > MaxPrecision || type.Scale > MaxScale))
            {
                yield return Fact($"A decimal has at most {MaxPrecision} digits in {server.Name}, and at most {MaxScale} of them after the point.");
            }
            if (type.MaxLength is { } length && becomes.Bytes is null && type.Kind is SharedTypeKind.Text or SharedTypeKind.Binary)
            {
                var (unit, name, most) = type.Kind == SharedTypeKind.Text ? ("characters", "varchar", MaxCharacters) : ("bytes", "varbinary", MaxBytes);
                yield return Loss(string.Create(CultureInfo.InvariantCulture, $"The limit of {length} {unit} is not kept: ")
                    + (length > most ? string.Create(CultureInfo.InvariantCulture, $"{name} has none above {most}.") : $"with it as {name} the table's rows would be longer than {server.Name} takes."));
            }
        }

        // ---- An existing table ----

        internal static MySqlTransferPlan Append(SharedTable source, MySqlCopyTable target, long maxPacket)
        {
            var server = target.Server;
            var remarks = new List<TransferRemark>();
            if (!target.CanRollBack)
            {
                remarks.Add(Blocks($"The table {target.Name} uses the storage engine {target.Info.Engine ?? "unknown"}, which can't undo a copy that fails half-way. Copy into a new table instead."));
            }
            if (target.Triggers.Count > 0)
            {
                remarks.Add(Fact("The target has triggers. Those for new rows run, and may change the copied rows or other tables."));
            }
            else if (target.HidesTriggers)
            {
                remarks.Add(Fact("If the target has triggers, those for new rows run, and may change the copied rows or other tables. MySQL shows triggers only to a user with the privilege TRIGGER."));
            }

            var columns = new List<MySqlTransferColumn>();
            var reviews = new List<TransferColumnReview>();
            foreach (var column in source.Columns)
            {
                if (Match(column.Name, source.Columns, target.Columns) is not { } match)
                {
                    reviews.Add(TransferColumnReview.Skipped(column));
                }
                else if (IsFilledByServer(match))
                {
                    reviews.Add(TransferColumnReview.NotWritten(column, $"{server.Name} fills the target's column itself"));
                }
                else
                {
                    var (never, stopsIf, remarksOfPair) = Pair(column, match, server);
                    if (match.Definition.Default is { } value && MySqlSourceColumns.NextValue().IsMatch(value))
                    {
                        remarksOfPair = [.. remarksOfPair, Loss("The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken.")];
                    }
                    reviews.Add(TransferColumnReview.Of(column, match.Name, Named(match), never is null ? remarksOfPair : [Blocks(never)], stopsIf));
                    if (never is null)
                    {
                        columns.Add(new MySqlTransferColumn(column, match, server));
                    }
                }
            }
            var written = reviews.Where(review => review.TargetName is not null).Select(review => review.TargetName!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var missing in target.Columns.Where(column => !column.IsNullable && !column.Edit.Column.HasDefault && !IsFilledByServer(column) && !written.Contains(column.Name)))
            {
                remarks.Add(Blocks($"Column {missing.Name} of the target takes no NULL and has no default, and no column of the source goes into it."));
            }
            var filled = MySqlTableCopySql.Filled(target, written);
            if (filled.InUtc && MySqlTableCopySql.UsesTheTimeZone(target, written) is { } what)
            {
                remarks.Add(Fact($"The copy runs in UTC, because it writes timestamps. If {what} use the current time or a timestamp, they have it in UTC."));
            }
            if (LongRows(columns, maxPacket) is { } longRows)
            {
                remarks.Add(longRows);
            }
            return new MySqlTransferPlan(TransferReview.Of(source, reviews, remarks, null), columns, null, filled);
        }

        // Generated columns, and the two that say how long a row was valid in a table of MariaDB with history.
        private static bool IsFilledByServer(MySqlCopyColumn column) => column.IsGenerated || column.Definition.IsRowPeriod;

        // The column of the same name, or else the only one that differs only in case (the spec's decision 16, as
        // SqlServerTableCopySql.Match). The target can't have two of those, but the source can.
        internal static MySqlCopyColumn? Match(string name, IReadOnlyList<SharedColumn> source, IReadOnlyList<MySqlCopyColumn> target)
        {
            if (target.FirstOrDefault(column => column.Name == name) is { } exact)
            {
                return exact;
            }
            bool IsName(string other) => string.Equals(other, name, StringComparison.OrdinalIgnoreCase);
            var candidates = target.Where(column => IsName(column.Name)).ToList();
            return candidates.Count == 1 && source.Count(column => IsName(column.Name)) == 1 ? candidates[0] : null;
        }

        // ---- One column into another ----

        // Never: why none of the source's values can go into the target's column, as a sentence. Otherwise StopsIf (as
        // TransferColumnReview has it) and what the user should know.
        internal static (string? Never, string? StopsIf, IReadOnlyList<TransferRemark> Remarks) Pair(SharedColumn source, MySqlCopyColumn target, MySqlServerInfo server)
        {
            var type = source.Type;
            var stops = new List<string>();
            var remarks = new List<TransferRemark>();
            var isUnknown = target.Definition.Unknown is not null || target.HasByteMembers || target.DataType == "vector";
            var fits = !isUnknown && target.Kind switch
            {
                MySqlEditKind.Integer or MySqlEditKind.Bit or MySqlEditKind.Year => IntoInteger(type, target, stops),
                MySqlEditKind.Decimal => IntoDecimal(type, target, stops),
                MySqlEditKind.Float or MySqlEditKind.Double => IntoFloat(type, target, stops),
                MySqlEditKind.Date => type.Kind == SharedTypeKind.Date,
                MySqlEditKind.Time => type.Kind == SharedTypeKind.Time && FractionFits(source, target, server, stops, remarks),
                MySqlEditKind.DateTime => IntoDateTime(source, target, server, stops, remarks),
                MySqlEditKind.Timestamp => type.Kind == SharedTypeKind.Instant && IntoTimestamp(source, target, server, stops, remarks),
                MySqlEditKind.Typed => target.DataType == "uuid" && type.Kind == SharedTypeKind.Uuid && IntoUuid(server, stops),
                MySqlEditKind.Text => IntoText(type, target, server, stops, remarks),
                MySqlEditKind.Binary => type.Kind == SharedTypeKind.Binary && IntoBinary(type, target, stops),
                MySqlEditKind.Json => type.Kind == SharedTypeKind.Json,
                _ => false
            };
            if (!fits && !isUnknown && type.Kind == SharedTypeKind.Text)
            {
                fits = true;
                if (WrittenAs(target) is not null)
                {
                    stops.Add($"a text isn't exactly how a value of {Named(target)} is written");
                    if (target.Kind == MySqlEditKind.Typed)
                    {
                        IntoUuid(server, stops);
                    }
                    else if (target.Kind == MySqlEditKind.Timestamp)
                    {
                        remarks.Add(MomentOnly(server));
                    }
                }
                else
                {
                    switch (target.Kind)
                    {
                        case MySqlEditKind.Json:
                            break;
                        case MySqlEditKind.Enum:
                            stops.Add("a text isn't one of the column's values, exactly as they are defined");
                            break;
                        case MySqlEditKind.Set:
                            stops.Add("a text isn't one or more of the column's values, in the order in which they are defined");
                            break;
                        case MySqlEditKind.Typed:
                            stops.Add($"{server.Name} can't read a text as {target.DataType}");
                            remarks.Add(Loss($"{server.Name} reads each text as {target.DataType} by its own rules: it can round it, shorten it or write it in another way."));
                            break;
                        default:
                            fits = false;
                            break;
                    }
                }
            }
            if (!fits)
            {
                return ($"Its values can't go into the target's column, which is {Named(target)}.", null, []);
            }
            if (target.Kind == MySqlEditKind.Json || target.Definition.IsJson)
            {
                if (type.Kind == SharedTypeKind.Text)
                {
                    stops.Add("a text isn't JSON");
                }
                if (type.Kind is SharedTypeKind.Text or SharedTypeKind.Json)
                {
                    stops.Add((server.TakesDeepJson ? "" : $"JSON has more than {(server.IsMariaDb ? 31 : 100)} levels or ") + "half of a surrogate pair in a text");
                }
                if (target.Kind == MySqlEditKind.Json)
                {
                    remarks.Add(Loss("JSON is kept by its value, not character by character: json drops blanks and the order of the names, and when a name comes twice it keeps the last one. "
                        + "It keeps a number as a whole number of 64 bits or as a double, so one with more than about 15 digits can change."));
                }
                else if (type.Kind == SharedTypeKind.Json)
                {
                    remarks.Add(Fact("JSON is stored as text, character by character."));
                }
            }
            // MariaDB's floating-point columns lose the sign, and so do MySQL's with a number of digits. A text can be a -0 only for them.
            if (IsFloat(type) && target.Kind is MySqlEditKind.Integer or MySqlEditKind.Bit or MySqlEditKind.Year or MySqlEditKind.Decimal
                || (IsFloat(type) || type.Kind == SharedTypeKind.Text) && target.Kind is MySqlEditKind.Float or MySqlEditKind.Double && (server.IsMariaDb || target.Edit.FixedDecimals is not null))
            {
                remarks.Add(Fact("A negative zero (-0) is stored as 0."));
            }
            if (target.Edit.FixedDecimals is { } places)
            {
                // -0.1 in a double(10,3) is -0.09999999999999998 for a comparison, and is shown as -0.100.
                remarks.Add(Fact(string.Create(CultureInfo.InvariantCulture, $"{server.Name} rounds what it stores in {target.ColumnType} to {places} decimal places itself. The column shows the same number, but a comparison can find that it is another one.")));
            }
            if (source.IsNullable && !target.IsNullable)
            {
                stops.Add("a value is NULL");
            }
            return (null, stops.Count == 0 ? null : string.Join(", or if ", stops), remarks);
        }

        // The type for a message. An enum's members can fill pages.
        internal static string Named(MySqlCopyColumn column) => column.Kind is MySqlEditKind.Enum or MySqlEditKind.Set ? column.DataType : column.ColumnType;

        // The shared type whose text a value of the target's type has: a text that is exactly that goes into the column. Null: no
        // text does, or other rules decide.
        internal static SharedType? WrittenAs(MySqlCopyColumn target) => target.Kind switch
        {
            // As wide as a bigint without a sign.
            MySqlEditKind.Integer or MySqlEditKind.Bit or MySqlEditKind.Year => SharedType.Decimal(20, 0),
            MySqlEditKind.Decimal => SharedType.Decimal(),
            MySqlEditKind.Float => SharedType.Float32,
            MySqlEditKind.Double => SharedType.Float64,
            MySqlEditKind.Date => SharedType.Date,
            MySqlEditKind.Time => SharedType.Time(SharedType.MaxFractionDigits),
            MySqlEditKind.DateTime => SharedType.DateTime(SharedType.MaxFractionDigits),
            MySqlEditKind.Timestamp => SharedType.Instant(SharedType.MaxFractionDigits),
            MySqlEditKind.Typed when target.DataType == "uuid" => SharedType.Uuid,
            _ => null
        };

        internal static bool IsUtf8(MySqlCopyColumn column) => column.Edit.CharacterSet is "utf8mb4" or "utf8mb3" or "utf8";

        // The digits of the largest number; null when it isn't a whole-number type.
        private static int? WholeDigits(SharedType type) => type.Kind switch
        {
            SharedTypeKind.Int16 => 5,
            SharedTypeKind.Int32 => 10,
            SharedTypeKind.Int64 => 19,
            _ => null
        };

        private static bool IsFloat(SharedType type) => type.Kind is SharedTypeKind.Float32 or SharedTypeKind.Float64;

        private static bool IsSigned(SharedType type) => WholeDigits(type) is not null || type.Kind == SharedTypeKind.Decimal || IsFloat(type);

        private static bool IntoInteger(SharedType type, MySqlCopyColumn target, List<string> stops)
        {
            if (type.Kind == SharedTypeKind.Boolean)
            {
                return target.Kind != MySqlEditKind.Year;
            }
            if (!IsSigned(type))
            {
                return false;
            }
            if (target.Kind == MySqlEditKind.Year)
            {
                stops.Add("a number isn't 0 or a year from 1901 to 2155");
                return true;
            }
            var (min, max) = MySqlTransferColumn.Range(target);
            if (max == 1)
            {
                stops.Add("a number isn't 0 or 1");
            }
            else if (IsFloat(type) || type.Kind == SharedTypeKind.Decimal && type.Scale != 0)
            {
                stops.Add($"a number isn't whole or is beyond {target.ColumnType}");
            }
            else
            {
                var most = type.Kind switch
                {
                    SharedTypeKind.Int16 => short.MaxValue,
                    SharedTypeKind.Int32 => int.MaxValue,
                    SharedTypeKind.Int64 => long.MaxValue,
                    // Whole numbers of so many digits.
                    _ => type.Precision > 20 ? Int128.MaxValue : Enumerable.Repeat((Int128)10, type.Precision!.Value).Aggregate((a, b) => a * b) - 1
                };
                if (most > max || -most < min)
                {
                    stops.Add($"a number is beyond {target.ColumnType}");
                }
            }
            return true;
        }

        private static bool IntoDecimal(SharedType type, MySqlCopyColumn target, List<string> stops)
        {
            if (!IsSigned(type))
            {
                return false;
            }
            var after = target.Edit.Scale;
            var before = MySqlTransferColumn.DigitsBefore(target);
            if (IsFloat(type))
            {
                stops.Add("a number is NaN or infinite, or has " + Digits(before, after));
            }
            else
            {
                var isDecimal = type.Kind == SharedTypeKind.Decimal;
                var tooLong = isDecimal ? type.Precision is null || type.Precision - type.Scale > before : WholeDigits(type) > before;
                var tooFine = isDecimal && (type.Scale is null || type.Scale > after);
                if (tooLong || tooFine)
                {
                    stops.Add("a number has " + Digits(tooLong ? before : null, tooFine ? after : null));
                }
            }
            NoNegatives(target, stops);
            return true;
        }

        private static string Digits(int? before, int? after)
            => string.Join(" or ", new[]
            {
                before is null ? null : string.Create(CultureInfo.InvariantCulture, $"more than {before} digits before the point"),
                after is null ? null : string.Create(CultureInfo.InvariantCulture, $"more than {after} {(before is null ? "digits after the point" : "after it")}")
            }.Where(part => part is not null));

        private static void NoNegatives(MySqlCopyColumn target, List<string> stops)
        {
            if (MySqlTransferColumn.IsUnsigned(target))
            {
                stops.Add("a number is negative");
            }
        }

        private static bool IntoFloat(SharedType type, MySqlCopyColumn target, List<string> stops)
        {
            if (!IsSigned(type))
            {
                return false;
            }
            var isFloat = target.Kind == MySqlEditKind.Float;
            var (name, digits, about) = isFloat ? ("float", 6, 7) : ("double", 15, 15);
            if (IsFloat(type))
            {
                stops.Add("a number is NaN or infinite");
                if (isFloat && type.Kind == SharedTypeKind.Float64)
                {
                    stops.Add("a number is beyond float or has more digits than float keeps (about 7)");
                }
            }
            else if ((WholeDigits(type) ?? type.Precision ?? int.MaxValue) > digits)
            {
                stops.Add($"a number has more digits than {name} keeps (about {about})");
            }
            // The server also refuses what is beyond the digits of a float(7,3).
            if (target.Edit.FixedDecimals is not null)
            {
                stops.Add($"a number has more digits than {target.ColumnType}");
            }
            NoNegatives(target, stops);
            return true;
        }

        private static bool FractionFits(SharedColumn source, MySqlCopyColumn target, MySqlServerInfo server, List<string> stops, List<TransferRemark> remarks)
        {
            if (new MySqlTransferColumn(source, target, server).CutsSeventhDigit)
            {
                remarks.Add(Loss($"{server.Name} keeps 6 digits of a second; a seventh is cut."));
            }
            else if (source.Type.FractionDigits > target.Edit.Precision)
            {
                stops.Add(string.Create(CultureInfo.InvariantCulture, $"a time has more than {target.Edit.Precision} digits of a second"));
            }
            return true;
        }

        // An Instant arrives as its time in UTC (MySqlTransferColumn).
        private static bool IntoDateTime(SharedColumn source, MySqlCopyColumn target, MySqlServerInfo server, List<string> stops, List<TransferRemark> remarks)
        {
            switch (source.Type.Kind)
            {
                case SharedTypeKind.Date:
                    remarks.Add(Fact("The time of day is 00:00:00."));
                    return true;
                case SharedTypeKind.Instant:
                    remarks.Add(Loss("The target's column keeps no offset: the times are stored in UTC."));
                    return FractionFits(source, target, server, stops, remarks);
                case SharedTypeKind.DateTime:
                    return FractionFits(source, target, server, stops, remarks);
                default:
                    return false;
            }
        }

        private static bool IntoTimestamp(SharedColumn source, MySqlCopyColumn target, MySqlServerInfo server, List<string> stops, List<TransferRemark> remarks)
        {
            var (first, last) = MySqlTransferColumn.TimestampRange(server);
            stops.Add($"a time is before {first} or after {last} in UTC");
            remarks.Add(MomentOnly(server));
            return FractionFits(source, target, server, stops, remarks);
        }

        private static TransferRemark MomentOnly(MySqlServerInfo server) => Loss($"{server.Name} keeps the moment, not the offset it was written in.");

        private static bool IntoBinary(SharedType type, MySqlCopyColumn target, List<string> stops)
        {
            var room = target.Edit.MaxLength;
            if (target.DataType == "binary")
            {
                stops.Add(string.Create(CultureInfo.InvariantCulture, $"a value doesn't have exactly {room} bytes"));
            }
            else if (HasLimit(room) && (type.MaxLength is null || type.MaxLength > room))
            {
                stops.Add(string.Create(CultureInfo.InvariantCulture, $"a value has more than {room} bytes"));
            }
            return true;
        }

        private static bool IntoUuid(MySqlServerInfo server, List<string> stops)
        {
            stops.Add($"{server.Name} doesn't take a UUID ({MySqlTransferColumn.OtherUuids})");
            return true;
        }

        // No value that reaches the app is as long as a longtext or a longblob can be.
        private static bool HasLimit(long room) => room < uint.MaxValue;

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

        private static bool IntoText(SharedType type, MySqlCopyColumn target, MySqlServerInfo server, List<string> stops, List<TransferRemark> remarks)
        {
            // MariaDB's json is a text, but only JSON goes into it.
            if (type.Kind == SharedTypeKind.Binary || target.Definition.IsJson && type.Kind is not (SharedTypeKind.Text or SharedTypeKind.Json))
            {
                return false;
            }
            var room = target.Edit.MaxLength;
            var countsCharacters = target.DataType is "char" or "varchar";
            if (type.Kind is SharedTypeKind.Text or SharedTypeKind.Json)
            {
                if (HasLimit(room) && (type.MaxLength is null || type.MaxLength * (countsCharacters ? 1L : 4L) > room))
                {
                    stops.Add(string.Create(CultureInfo.InvariantCulture, $"a text {(countsCharacters ? $"has more than {room} characters" : $"takes more than {room} bytes")}"));
                }
                if (target.DataType == "char")
                {
                    stops.Add("a text ends with a blank, which the column cuts off");
                }
                if (target.Edit.CharacterSet != "utf8mb4")
                {
                    stops.Add($"a text has a character that the column's character set lacks ({target.Edit.CharacterSet})");
                }
            }
            else
            {
                remarks.Add(Fact("The values are written as text."));
                if (HasLimit(room) && (WrittenLength(type) is not { } length || length > room))
                {
                    stops.Add(string.Create(CultureInfo.InvariantCulture, $"a value has more than {room} characters"));
                }
            }
            return true;
        }

        // ---- Names and remarks ----

        // Why the servers can't have a table or a column of this name; null when they can.
        private static string? InvalidName(string what, string name, MySqlServerInfo server)
            => name.Length == 0 || name.Contains((char)0) ? $"The {what} name has a character that {server.Name} doesn't take in a name, or none at all."
                // Names are utf8mb3: MySQL would write ? for such a character, without a word.
                : name.Any(char.IsSurrogate) ? $"The {what} name has a character that MySQL and MariaDB don't allow in names, such as an emoji."
                : name[^1] is ' ' or (>= '\t' and <= '\r') ? $"The {what} name ends with a blank, which {server.Name} doesn't take in a name."
                : name.Length > MaxNameLength ? $"The {what} name is longer than {server.Name}'s limit of {MaxNameLength} characters."
                : what == "table" && FileNameLength(name) > MaxFileNameLength ? $"The table name is too long for the name of its file, where {server.Name} writes most characters but letters and digits, such as - or 漢, as five."
                : what == "column" && InnoDbColumns.Contains(name) ? "InnoDB, which stores the table, has a column of this name itself, so no other can have it."
                : null;

        // A table's file has its name: plain letters, digits and _ as they are, other characters as @ and four hexadecimal digits, and
        // most letters of the alphabets of Europe and some more as @ and two. Which exactly isn't documented, so these ranges count as short
        // here; what gets through is refused by the server when the filled table gets its name, and leaves nothing.
        private static int FileNameLength(string name) => name.Sum(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? 1
            : c is (>= (char)0x00C0 and <= (char)0x05FF) or (>= (char)0x1E00 and <= (char)0x1FFF) or (>= (char)0x2160 and <= (char)0x217F) or (>= (char)0x24B0 and <= (char)0x24EF) or (>= (char)0xFF20 and <= (char)0xFF5F) ? 3 : 5);

        // Whether the server can be asked about the name at all.
        internal static bool CanBeName(string name, MySqlServerInfo server) => InvalidName("table", name, server) is null;

        // A row travels in one statement.
        private static TransferRemark? LongRows(IEnumerable<MySqlTransferColumn> columns, long maxPacket)
            => columns.Any(column => column.Source.Type is { Kind: SharedTypeKind.Text or SharedTypeKind.Binary or SharedTypeKind.Json } type
                    && (type.MaxLength is not { } length || length * 4L > maxPacket))
                ? Fact(string.Create(CultureInfo.InvariantCulture, $"The server takes at most {maxPacket:N0} bytes in one statement (max_allowed_packet). A row that is longer stops the copy."))
                : null;

        private static TransferRemark Fact(string text) => new(TransferRemarkWeight.Fact, text);
        private static TransferRemark Loss(string text) => new(TransferRemarkWeight.Loss, text);
        private static TransferRemark Blocks(string text) => new(TransferRemarkWeight.Blocks, text);
    }
}

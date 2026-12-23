using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;
using System.Text.RegularExpressions;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // The table's line in information_schema.TABLES (MySqlSourceDefinition).
    internal sealed class MySqlSourceTableRow
    {
        public string TableType { get; init; } = "";
        public string? Engine { get; init; }
        public long? Rows { get; init; }
    }

    // A column's line in information_schema.COLUMNS (MySqlSourceDefinition).
    internal sealed class MySqlSourceColumnRow
    {
        public string Name { get; init; } = "";
        // DATA_TYPE: "int", "varchar", "enum"…
        public string DataType { get; init; } = "";
        // COLUMN_TYPE: "int unsigned", "varchar(20)", "enum('a','b')".
        public string ColumnType { get; init; } = "";
        public string? CharacterSet { get; init; }
        public bool IsNullable { get; init; }
        public string? ColumnDefault { get; init; }
        public string Extra { get; init; } = "";
        // What the login may do with the column: "select,insert".
        public string Privileges { get; init; } = "";
        // CHARACTER_MAXIMUM_LENGTH: characters of char and varchar, of an enum's longest member and of a set's members together; bytes
        // of binary and varbinary.
        public long? MaxLength { get; init; }
        public long? Precision { get; init; }
        public long? Scale { get; init; }
        public long? DateTimePrecision { get; init; }
        // Set later, from the table's definition.
        public int? KeyPosition { get; set; }
        // MariaDB's json is a longtext with a check, which only SHOW CREATE TABLE tells every login.
        public bool IsJsonText { get; set; }
    }

    // How a column's values arrive (MySqlSourceColumn.Select) and become shared texts (MySqlSourceValues).
    internal enum MySqlSourceForm
    {
        // The server's text, which is ASCII.
        Plain,
        // A number, which the driver reads. Also for a float: every float is a double too.
        Double,
        // Seconds since 1970, in UTC.
        Timestamp,
        // The bytes of the column's own Unicode character set.
        UnicodeText,
        // UTF-8, made by the server from another character set.
        ConvertedText,
        Json,
        Bytes,
        // A vector's bytes in hexadecimal digits.
        Vector,
        // Well-known text, with the geometry's own bytes as the check.
        Geometry
    }

    // A column, and how its values are asked for.
    internal sealed record MySqlSourceColumn(SharedColumn Shared, MySqlSourceForm Form, string Select)
    {
        // UnicodeText: how the server writes the characters.
        public string CharacterSet { get; init; } = "utf8mb4";
        // For a Select that can be NULL although the column isn't. This one is NULL only when the column is. Otherwise it is a number,
        // which MySqlSourceValues has names for, and for a Geometry the column's bytes. The Selects without a check give a few digits
        // or the column itself, and never NULL for a value.
        public string? Check { get; init; }
        // For a type without a small limit: what is never more than the characters its value takes (MySqlTransferSource.MaxRowChars).
        public string? Size { get; init; }
    }

    // MySQL's and MariaDB's types as shared types, and what of a table is lost on the way. Pure, so it has unit tests.
    internal static partial class MySqlSourceColumns
    {
        // The character sets of which the server converts every code to Unicode, each to its own character. From all the others some or
        // many become a "?" without a word (tried with every code of one and two bytes of every set that the two servers have).
        private static readonly HashSet<string> LosslessSets = new(StringComparer.OrdinalIgnoreCase)
        {
            "armscii8", "cp850", "cp852", "cp866", "gb18030", "keybcs2", "koi8r", "koi8u", "latin1", "latin2", "latin5", "latin7", "macce", "macroman"
        };

        private const string BadBytes = "a text has bytes that are no character of its character set";
        private const string HalfACharacter = "a text has half of a character (a surrogate without its pair)";
        private const string BadJson = "a text isn't valid JSON (the server's own check lets a few through, such as 1.)";
        private const string BadCoordinate = "a geometry has a coordinate that is no number (NaN or infinity)";
        private const string EmptyPart = "a geometry has a part without points";
        private const string BadDate = "a date isn't in the calendar (0000-00-00 or 2024-02-31)";

        // An enum or set with many members would fill the review.
        private const int MaxTypeLength = 60;

        internal static bool CanRead(MySqlSourceColumnRow row)
            => row.Privileges.Split(',').Contains("select", StringComparer.OrdinalIgnoreCase);

        // Null: the app doesn't know the type.
        internal static MySqlSourceColumn? Column(MySqlSourceColumnRow row, bool isMariaDb)
        {
            var name = Quote(row.Name);
            var kind = MySqlEditColumn.KindOf(row.DataType, isMariaDb);
            var isVector = row.DataType.Equals("vector", StringComparison.OrdinalIgnoreCase);
            if (TypeOf(row, kind, isVector) is not { } type)
            {
                return null;
            }
            var remarks = new List<TransferRemark>();
            Describe(row, kind, isMariaDb, remarks);
            var shared = new SharedColumn
            {
                Name = row.Name,
                Type = type,
                SourceType = SourceTypeOf(row),
                IsNullable = row.IsNullable,
                KeyPosition = row.KeyPosition,
                IsNumbered = IsNumbered(row, type, remarks),
                IsAsText = isVector || kind is MySqlEditKind.Enum or MySqlEditKind.Set or MySqlEditKind.Spatial
                    || (kind == MySqlEditKind.Typed && type.Kind == SharedTypeKind.Text),
                StopsIf = StopsIf(row, kind, isMariaDb),
                Remarks = remarks
            };

            if (isVector)
            {
                return new MySqlSourceColumn(shared, MySqlSourceForm.Vector, $"HEX({name})") { Check = HasValue(name) };
            }
            var isLong = type is { Kind: SharedTypeKind.Text or SharedTypeKind.Json or SharedTypeKind.Binary, MaxLength: null };
            switch (kind)
            {
                case MySqlEditKind.Text or MySqlEditKind.Enum or MySqlEditKind.Set:
                    var set = CharacterSetOf(row);
                    var size = isLong ? $"LENGTH({name}) DIV 4" : null;
                    if (IsUnicode(set))
                    {
                        return new MySqlSourceColumn(shared, MySqlSourceForm.UnicodeText, name) { CharacterSet = set, Size = size };
                    }
                    var converted = $"CONVERT({name} USING utf8mb4)";
                    return new MySqlSourceColumn(shared, MySqlSourceForm.ConvertedText, converted)
                    {
                        Check = LosslessSets.Contains(set) ? HasValue(name) : LostCharacters(name, converted),
                        Size = size
                    };
                case MySqlEditKind.Json:
                    return new MySqlSourceColumn(shared, MySqlSourceForm.Json, name) { Size = $"JSON_STORAGE_SIZE({name}) DIV 4" };
                case MySqlEditKind.Binary:
                    return new MySqlSourceColumn(shared, MySqlSourceForm.Bytes, name) { Size = isLong ? $"2 * LENGTH({name})" : null };
                case MySqlEditKind.Spatial:
                    return new MySqlSourceColumn(shared, MySqlSourceForm.Geometry, $"ST_AsText({name})") { Check = name, Size = $"LENGTH({name}) DIV 4" };
                case MySqlEditKind.Timestamp:
                    // The moment itself, whatever the session's time zone is.
                    return new MySqlSourceColumn(shared, MySqlSourceForm.Timestamp, $"CAST(UNIX_TIMESTAMP({name}) AS CHAR)");
                case MySqlEditKind.Float or MySqlEditKind.Double:
                    // A float by itself is sent with 6 digits, and one of float(M,D) or double(M,D) rounded. Not as a text: MySQL cuts that
                    // at 22 characters, so -1.2345678901234568e-300 would lose two digits without a word (tried).
                    return new MySqlSourceColumn(shared, MySqlSourceForm.Double, $"CAST({name} AS DOUBLE)");
                case MySqlEditKind.Bit:
                    return new MySqlSourceColumn(shared, MySqlSourceForm.Plain, $"CAST({name} + 0 AS CHAR)");
                default:
                    return new MySqlSourceColumn(shared, MySqlSourceForm.Plain, $"CAST({name} AS CHAR)");
            }
        }

        internal static LeftOutColumn LeftOut(MySqlSourceColumnRow row, string reason) => new(row.Name, SourceTypeOf(row), reason, row.KeyPosition is not null);

        // About the whole table. hasTableRight: false for a login that may only read single columns. isKeyUnknown: the server
        // names no primary key, and doesn't say that it hides one.
        internal static IEnumerable<TransferRemark> TableRemarks(MySqlSourceTableRow table, bool canRead, bool hasTableRight, bool isKeyUnknown, bool hasPeriodKey)
        {
            if (!canRead)
            {
                yield return new TransferRemark(TransferRemarkWeight.Blocks, "You aren't allowed to read this table.");
                yield break;
            }
            if (!hasTableRight)
            {
                yield return Loss("You have rights to single columns of this table only. If it has more columns, the server doesn't show them, and they aren't copied.");
            }
            if (isKeyUnknown)
            {
                yield return Loss("The server doesn't tell you whether the table has a primary key, so none is copied.");
            }
            if (table.TableType.Equals("SYSTEM VERSIONED", StringComparison.OrdinalIgnoreCase))
            {
                yield return Loss("Only the table's current rows are copied, not their history.");
            }
            if (hasPeriodKey)
            {
                yield return Loss("The primary key also keeps periods from overlapping (WITHOUT OVERLAPS), which isn't copied.");
            }
            switch (table.Engine?.ToLowerInvariant())
            {
                // One SELECT sees one moment.
                case "innodb":
                    break;
                // Tried: who changes or deletes rows waits until the SELECT is done, and it doesn't see rows that are added.
                case "myisam" or "aria" or "memory" or "csv":
                    yield return new TransferRemark(TransferRemarkWeight.Fact, $"While the rows are read, others can't change them: the storage engine {table.Engine} locks the table.");
                    break;
                default:
                    yield return Loss($"The app doesn't know whether the storage engine {table.Engine ?? "of this table"} keeps others from changing rows during the copy. Rows that are changed meanwhile may be missing, doubled or half old.");
                    break;
            }
        }

        // ---- Types ----

        private static SharedType? TypeOf(MySqlSourceColumnRow row, MySqlEditKind kind, bool isVector) => kind switch
        {
            _ when isVector => SharedType.Text(),
            MySqlEditKind.Integer => IntegerOf(row),
            MySqlEditKind.Decimal => SharedType.Decimal((int)row.Precision!.Value, (int)(row.Scale ?? 0)),
            MySqlEditKind.Float => SharedType.Float32,
            MySqlEditKind.Double => SharedType.Float64,
            // The smallest that holds all its bits.
            MySqlEditKind.Bit => row.Precision switch
            {
                <= 15 => SharedType.Int16,
                <= 31 => SharedType.Int32,
                <= 63 => SharedType.Int64,
                _ => SharedType.Decimal(20, 0)
            },
            MySqlEditKind.Year => SharedType.Int16,
            MySqlEditKind.Date => SharedType.Date,
            MySqlEditKind.DateTime => SharedType.DateTime((int)(row.DateTimePrecision ?? 0)),
            MySqlEditKind.Timestamp => SharedType.Instant((int)(row.DateTimePrecision ?? 0)),
            MySqlEditKind.Time => SharedType.Time((int)(row.DateTimePrecision ?? 0)),
            MySqlEditKind.Text => row.IsJsonText ? SharedType.Json : row.DataType.ToLowerInvariant() switch
            {
                "char" or "varchar" => SharedType.Text((int)row.MaxLength!.Value),
                // 255 bytes, so never more characters.
                "tinytext" => SharedType.Text(255),
                _ => SharedType.Text()
            },
            MySqlEditKind.Enum or MySqlEditKind.Set => SharedType.Text((int?)row.MaxLength),
            MySqlEditKind.Json => SharedType.Json,
            MySqlEditKind.Typed => row.DataType.ToLowerInvariant() switch
            {
                "uuid" => SharedType.Uuid,
                // The longest texts: 255.255.255.255, and eight groups of four digits.
                "inet4" => SharedType.Text(15),
                _ => SharedType.Text(39)
            },
            MySqlEditKind.Binary => row.DataType.ToLowerInvariant() switch
            {
                "binary" or "varbinary" => SharedType.Binary((int)row.MaxLength!.Value),
                "tinyblob" => SharedType.Binary(255),
                _ => SharedType.Binary()
            },
            MySqlEditKind.Spatial => SharedType.Text(),
            _ => null
        };

        // tinyint(1) too: it holds any number of a tinyint, and the app shows it as one everywhere.
        private static SharedType IntegerOf(MySqlSourceColumnRow row)
        {
            var isUnsigned = row.ColumnType.Contains(" unsigned", StringComparison.OrdinalIgnoreCase);
            return row.DataType.ToLowerInvariant() switch
            {
                "tinyint" => SharedType.Int16,
                "smallint" => isUnsigned ? SharedType.Int32 : SharedType.Int16,
                "mediumint" => SharedType.Int32,
                "bigint" => isUnsigned ? SharedType.Decimal(20, 0) : SharedType.Int64,
                _ => isUnsigned ? SharedType.Int64 : SharedType.Int32
            };
        }

        private static string SourceTypeOf(MySqlSourceColumnRow row)
        {
            if (row.IsJsonText)
            {
                return "json";
            }
            if (HasMembers(row))
            {
                return row.ColumnType.Length > MaxTypeLength ? row.DataType + "(…)" : row.ColumnType;
            }
            // MariaDB writes " /*M!100301 COMPRESSED*/" after the type.
            return row.ColumnType.Split(" /*")[0];
        }

        // An enum or a set, whose type has texts of the user in it: a word in there says nothing about the column.
        private static bool HasMembers(MySqlSourceColumnRow row) => MySqlEditColumn.KindOf(row.DataType, false) is MySqlEditKind.Enum or MySqlEditKind.Set;

        private static string? StopsIf(MySqlSourceColumnRow row, MySqlEditKind kind, bool isMariaDb)
        {
            var clauses = kind switch
            {
                MySqlEditKind.Date or MySqlEditKind.DateTime => [BadDate],
                MySqlEditKind.Timestamp => ["a date is 0000-00-00 00:00:00"],
                MySqlEditKind.Time => ["a time is negative, or 24 hours or more"],
                MySqlEditKind.Text or MySqlEditKind.Enum or MySqlEditKind.Set => TextStops(CharacterSetOf(row), isMariaDb),
                // MySQL doesn't store the second one.
                MySqlEditKind.Spatial => isMariaDb ? [BadCoordinate, EmptyPart] : [BadCoordinate],
                _ => new List<string>()
            };
            if (row.IsJsonText)
            {
                clauses.Add(BadJson);
            }
            return clauses.Count == 0 ? null : string.Join(", or if ", clauses);
        }

        private static List<string> TextStops(string set, bool isMariaDb)
            => set == "ucs2" || (isMariaDb && set is "utf8mb3") ? [HalfACharacter]
                : IsUnicode(set) || LosslessSets.Contains(set) ? []
                : [BadBytes];

        // ---- What else is said about a column ----

        private static void Describe(MySqlSourceColumnRow row, MySqlEditKind kind, bool isMariaDb, List<TransferRemark> remarks)
        {
            if (row.DataType.Equals("char", StringComparison.OrdinalIgnoreCase))
            {
                remarks.Add(Fact("The blanks that fill up a char are left out."));
            }
            if (!HasMembers(row) && row.ColumnType.Contains("zerofill", StringComparison.OrdinalIgnoreCase))
            {
                remarks.Add(Fact("The zeros that the server shows in front of a number (zerofill) aren't copied."));
            }
            if (kind is MySqlEditKind.Float or MySqlEditKind.Double && row.Scale is { } digits)
            {
                remarks.Add(Fact(string.Create(CultureInfo.InvariantCulture, $"The server shows this number rounded to {digits} digits after the point. The stored number is copied, which can have more.")));
            }
            if (kind == MySqlEditKind.Spatial)
            {
                remarks.Add(Loss("The number of the coordinate system (SRID) isn't in the text."));
                if (!isMariaDb)
                {
                    remarks.Add(Fact("In a geographic coordinate system (SRID 4326, say) the text has the latitude before the longitude, as MySQL writes it."));
                }
            }
            if (row.Extra.Contains("INVISIBLE", StringComparison.OrdinalIgnoreCase))
            {
                remarks.Add(Fact("The column is invisible in the source: SELECT * doesn't show it."));
            }
        }

        private static bool IsNumbered(MySqlSourceColumnRow row, SharedType type, List<TransferRemark> remarks)
        {
            var isAutoIncrement = row.Extra.Contains("auto_increment", StringComparison.OrdinalIgnoreCase);
            var hasSequence = row.ColumnDefault is { } value && NextValue().IsMatch(value);
            if (!isAutoIncrement && !hasSequence)
            {
                return false;
            }
            if (type is not { Kind: SharedTypeKind.Int16 or SharedTypeKind.Int32 or SharedTypeKind.Int64 } and not { Kind: SharedTypeKind.Decimal, Scale: 0 })
            {
                remarks.Add(Loss($"The source numbers this column, which isn't copied for {row.DataType}."));
                return false;
            }
            if (hasSequence)
            {
                // Its step can only be read with a right to the sequence, so it isn't asked for.
                remarks.Add(Loss("The source numbers this column with a sequence. Its steps and limits aren't copied."));
            }
            return true;
        }

        // ---- Character sets ----

        // The catalog's names are plain. "utf8" is what older servers call utf8mb3.
        private static string CharacterSetOf(MySqlSourceColumnRow row)
            => row.CharacterSet?.ToLowerInvariant() switch
            {
                null => "utf8mb4",
                "utf8" => "utf8mb3",
                var set => set
            };

        private static bool IsUnicode(string set) => set is "utf8mb4" or "utf8mb3" or "ucs2" or "utf16" or "utf16le" or "utf32";

        private static string HasValue(string name) => $"IF({name} IS NULL, NULL, 0)";

        // Whether CONVERT lost something (1): it says so with a "?", a U+FFFD, or fewer characters. Counted in both texts, because a "?"
        // can be the value's own. REPLACE by "??" and not by nothing, and not for an empty text: in one sql_mode of MariaDB '' is NULL.
        // 2: REPLACE gave NULL, as it does for a text with a "?" that is longer than max_allowed_packet.
        private static string LostCharacters(string name, string converted)
            => $"IF({name} IS NULL, NULL, COALESCE(CHAR_LENGTH({name}) > 0 AND (CHAR_LENGTH({name}) <> CHAR_LENGTH({converted}) "
                + $"OR CHAR_LENGTH(REPLACE({name}, '?', '??')) <> CHAR_LENGTH(REPLACE({converted}, '?', '??')) "
                + $"OR LOCATE(_utf8mb4 X'EFBFBD', {converted} COLLATE utf8mb4_bin) > 0), 2))";

        private static TransferRemark Fact(string text) => new(TransferRemarkWeight.Fact, text);

        private static TransferRemark Loss(string text) => new(TransferRemarkWeight.Loss, text);

        // Exactly the next number of a sequence, as MariaDB writes the default.
        [GeneratedRegex(@"^nextval\(`(?:[^`]|``)+`\.`(?:[^`]|``)+`\)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        internal static partial Regex NextValue();
    }
}

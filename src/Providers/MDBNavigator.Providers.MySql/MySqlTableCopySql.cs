using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // The table row of MySqlCopyCatalog's query.
    internal sealed class MySqlCopyTableRow
    {
        public string? Engine { get; init; }
        // ENGINES.TRANSACTIONS.
        public string? Transactions { get; init; }
        // An estimate, for InnoDB.
        public long? Rows { get; init; }
        public string? Collation { get; init; }
    }

    internal sealed class MySqlCopyColumn(MySqlEditColumnRow row, bool isMariaDb, MySqlColumnDefinition definition)
    {
        internal MySqlEditColumn Edit { get; } = new(row, null, isMariaDb);
        internal MySqlColumnDefinition Definition { get; } = definition;
        internal string Name => row.Name;
        internal MySqlEditKind Kind => Edit.Kind;
        internal string DataType { get; } = row.DataType.ToLowerInvariant();
        // COLUMN_TYPE without MariaDB's comment about compression.
        internal string ColumnType { get; } = row.ColumnType.EndsWith("*/", StringComparison.Ordinal) ? row.ColumnType[..row.ColumnType.LastIndexOf(" /*", StringComparison.Ordinal)] : row.ColumnType;
        internal long? OctetLength => row.OctetLength;
        private bool HasMembers => Kind is MySqlEditKind.Enum or MySqlEditKind.Set;
        // MySQL's catalog has neither for an enum or a set of the character set binary; MariaDB's says binary.
        internal string? CharacterSet => row.CharacterSet ?? (HasMembers ? "binary" : null);
        internal string? Collation => row.Collation ?? (HasMembers ? "binary" : null);
        // Members that are bytes, not characters: of binary, or written as x'ff', as MySQL does for those that are no text.
        internal bool HasByteMembers => HasMembers && (CharacterSet == "binary" || ColumnType.Contains("(x'", StringComparison.Ordinal) || ColumnType.Contains(",x'", StringComparison.Ordinal));
        internal bool IsNullable => row.IsNullable;
        internal bool IsGenerated => Edit.Column.ReadOnly == ColumnReadOnlyReason.Generated;
        // The server gives ? for a character outside the basic plane, so such a list isn't sure.
        internal bool HasUnclearMembers => HasMembers && ColumnType.Contains('?');
    }

    internal sealed class MySqlCopyTable
    {
        internal string Name { get; init; } = "";
        internal MySqlCopyTableRow Info { get; init; } = new();
        internal IReadOnlyList<MySqlCopyColumn> Columns { get; init; } = [];
        internal MySqlTableDefinition Definition { get; init; } = new();
        internal IReadOnlyList<string> Triggers { get; init; } = [];
        // MySQL doesn't list them to a user without the privilege.
        internal bool HidesTriggers { get; init; }
        internal MySqlServerInfo Server { get; init; } = new(false, new Version());
        internal bool CanRollBack => Info.Transactions == "YES";
    }

    // How one column travels. Select gives its value on the source: a text or bytes (MySqlRowWriter).
    // Size: an expression for the value's bytes, for a type that can hold more than a row should.
    internal sealed record MySqlCopyWrite(string Source, string Target, string Select, MySqlValueForm Form, string? CharacterSet, string? Size,
        bool RefusesNull, bool IsNotNull, bool IsEnumNumber, bool IsMySqlJson, bool IsJsonText, long MaxBytes);

    // Fills: the target's own columns that get the time of the copy (see Append).
    // InUtc: the target session needs time_zone '+00:00', because a timestamp is written.
    // Computed: the target's columns that its server computes during the copy. AreShortNamesSure: see MySqlComputedColumns.
    internal sealed record MySqlCopyPlan(IReadOnlyList<MySqlCopyWrite> Writes, IReadOnlyList<string> Skipped, IReadOnlyList<string> Notes, bool InUtc,
        IReadOnlyList<(string Target, string Value)> Fills, Func<string, string>? CreateTable = null, IReadOnlyList<string>? Computed = null,
        bool AreShortNamesSure = false);

    // Of an existing table (MySqlTableCopySql.Filled). InUtc, Fills, Computed, AreShortNamesSure: as in MySqlCopyPlan.
    internal sealed record MySqlFilledColumns(bool InUtc, IReadOnlyList<(string Target, string Value)> Fills, IReadOnlyList<string> Computed, bool AreShortNamesSure);

    // What a copy makes, reads and writes, worked out from the two catalogs. Pure, so it has unit tests.
    // A value arrives as it was, or the copy is refused or fails (docs/plans/2.10k-copy-table.md, decisions 3 to 9).
    internal static partial class MySqlTableCopySql
    {
        // The mode in which the source's definition is read: SHOW CREATE TABLE leaves nothing out in it.
        internal const string SourceSqlMode = "";

        // The mode in which the source's rows are read: the session's own, so that a virtual column gives what clients see
        // (str_to_date, an unsigned subtraction). Only not the one word that changes what a char gives.
        internal static string RowSqlMode(string sessionMode)
            => string.Join(",", sessionMode.Split(',').Where(word => !word.Equals("PAD_CHAR_TO_FULL_LENGTH", StringComparison.OrdinalIgnoreCase)));
        // For a new table. A stored 0000-00-00 or 2026-02-31 has to go in again.
        internal const string CreateSqlMode = "STRICT_ALL_TABLES,NO_AUTO_VALUE_ON_ZERO,ALLOW_INVALID_DATES";

        // For an existing table: what an apply of Edit Data runs in, and the stored dates as for a new one.
        internal static string AppendSqlMode(string sessionMode)
        {
            var words = MySqlTableEdits.ApplySqlMode(sessionMode).Split(',')
                .Where(word => !word.Equals("NO_ZERO_DATE", StringComparison.OrdinalIgnoreCase) && !word.Equals("NO_ZERO_IN_DATE", StringComparison.OrdinalIgnoreCase)
                    // A word for several others, these two among them.
                    && !word.Equals("TRADITIONAL", StringComparison.OrdinalIgnoreCase)
                    && !word.Equals("ALLOW_INVALID_DATES", StringComparison.OrdinalIgnoreCase));
            return string.Join(",", words.Append("ALLOW_INVALID_DATES"));
        }

        // A row of more bytes than this isn't copied: the driver holds a whole row in memory, several times over while it is sent, and
        // two copies can run at once. Twice MariaDB's default max_allowed_packet, half of MySQL's.
        internal const long MaxRowBytes = 32L * 1024 * 1024;

        // ---- The catalogs ----

        // The columns of a table, from information_schema.COLUMNS (rows) and SHOW CREATE TABLE. A column that only one of the two
        // lists has can't be copied, and mustn't be forgotten.
        internal static List<MySqlCopyColumn> Columns(string table, IEnumerable<MySqlEditColumnRow> rows, MySqlTableDefinition definition, bool isMariaDb)
        {
            var lines = definition.Columns.ToDictionary(column => column.Name, StringComparer.Ordinal);
            var columns = rows.Select(row => new MySqlCopyColumn(row, isMariaDb,
                lines.Remove(row.Name, out var line) ? line : new MySqlColumnDefinition { Name = row.Name, Unknown = "no line in SHOW CREATE TABLE" })).ToList();
            return lines.Count == 0 ? columns
                : throw Refused($"The server's catalog doesn't list the column {Quote(lines.Keys.First())} of the table {table}, so it can't be copied.");
        }

        // ---- Time zones ----

        // A stored generated column of a new table is worked out by the target, in the UTC that the copy writes in; the source worked
        // it out in the zone of whoever wrote the row. Which expressions give another value then can't be listed (a text with an
        // offset, a time that becomes a date, %Z), so every one that has to do with dates or times counts: by its type, by a column
        // it uses, or by a word of its expression, through which a text or a json becomes a date or a time.
        internal static bool MayDependOnTimeZone(MySqlCopyColumn column, MySqlCopyTable table) => MayDependOnTimeZone(column, table, []);

        private static bool MayDependOnTimeZone(MySqlCopyColumn column, MySqlCopyTable table, HashSet<MySqlCopyColumn> seen)
        {
            if (column.Definition.Generated is not { } expression || !seen.Add(column))
            {
                return false;
            }
            // A column's name is no word of the expression: the column itself is looked at.
            return IsTemporal(column) || TemporalWords().IsMatch(TextsAndNames().Replace(expression, "$1"))
                || table.Columns.Any(other => expression.Contains(other.Edit.Quoted, StringComparison.OrdinalIgnoreCase)
                    && (IsTemporal(other) || MayDependOnTimeZone(other, table, seen)));
        }

        private static bool IsTemporal(MySqlCopyColumn column)
            => column.Kind is MySqlEditKind.Date or MySqlEditKind.DateTime or MySqlEditKind.Timestamp or MySqlEditKind.Time or MySqlEditKind.Year;

        // Parts of the names of the functions, types and variables with dates and times; a text counts too.
        [GeneratedRegex("date|time|stamp|day|month|year|quarter|week|hour|minute|second|now|interval|period|unix|tz|to_char", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex TemporalWords();

        // A text of an expression (group 1), or a name in backticks.
        [GeneratedRegex(@"('(?:[^'\\]|\\.|'')*'|""(?:[^""\\]|\\.|"""")*"")|`(?:[^`]|``)*`", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
        private static partial Regex TextsAndNames();

        // ---- Texts in expressions ----

        // The server may show a ? in a text of an expression instead of a character that it can't write there, such as an emoji.
        internal static bool HasQuestionMarkInText(string expression)
            => TextsAndNames().Matches(expression).Any(match => match.Groups[1].Value.Contains('?'));

        // The expression of a generated column or of a default, as SHOW CREATE TABLE writes it, for a table that is made from it
        // where MariaDB is one of the two servers. Null when that can't be done for sure.
        // - MariaDB 11.8 reads a text with a character set before it (_utf8mb4'é', as MySQL writes every text) wrongly in a
        //   generated column: é becomes the text xC3xA9, a\\b loses its backslash, \' isn't read at all. A text without one it
        //   reads exactly, with '' for a quote. So such a text of MySQL loses its character set, which is the connection's anyway.
        // - MariaDB also shows such texts wrongly in SHOW CREATE TABLE: é as xC3xA9, a line break as x0A. From MariaDB such a text is
        //   taken only when it has plain letters, digits and signs, and no text that looks like those bytes: after a character set
        //   that isn't Unicode's, MariaDB shows the bytes without the character set.
        internal static string? ExpressionForMariaDb(string expression) => Rewritten(expression, fromMariaDb: false);

        internal static bool IsShownRightByMariaDb(string expression) => Rewritten(expression, fromMariaDb: true) is not null;

        private static string? Rewritten(string expression, bool fromMariaDb)
        {
            var result = new StringBuilder();
            var copied = 0;
            for (var i = 0; i < expression.Length; i++)
            {
                var c = expression[i];
                if (c == '`')
                {
                    i = expression.IndexOf('`', i + 1);
                    if (i < 0)
                    {
                        return null;
                    }
                    continue;
                }
                // A number written as bytes after a character set, which MariaDB reads as wrongly as a text there.
                if (c == '_' && (i == 0 || !IsWord(expression[i - 1])) && IntroducedBytes().IsMatch(expression, i))
                {
                    return null;
                }
                if (c is not ('\'' or '"'))
                {
                    continue;
                }
                var content = new StringBuilder();
                var isPlain = true;
                var end = i + 1;
                for (; end < expression.Length; end++)
                {
                    var next = end + 1 < expression.Length ? expression[end + 1] : '\0';
                    if (expression[end] == '\\')
                    {
                        isPlain = false;
                        // A quote is written '', and every other escape stays as it is.
                        content.Append(next == '\'' ? "''" : "\\" + next);
                        end++;
                    }
                    else if (expression[end] == c)
                    {
                        if (next != c)
                        {
                            break;
                        }
                        isPlain = false;
                        content.Append(c).Append(c);
                        end++;
                    }
                    else
                    {
                        isPlain &= expression[end] is >= ' ' and <= '~';
                        content.Append(expression[end]);
                    }
                }
                if (end >= expression.Length)
                {
                    return null;
                }
                if (fromMariaDb && LooksLikeBytes().IsMatch(content.ToString()))
                {
                    return null;
                }
                var introducer = Introducer().Match(expression[..i]);
                if (!introducer.Success || !isPlain)
                {
                    if (introducer.Success && (fromMariaDb || !UnicodeIntroducers.Contains(introducer.Groups[1].Value)))
                    {
                        return null;
                    }
                    if (!fromMariaDb)
                    {
                        result.Append(expression, copied, (introducer.Success ? introducer.Index : i) - copied).Append(c).Append(content).Append(c);
                        copied = end + 1;
                    }
                }
                i = end;
            }
            return result.Append(expression, copied, expression.Length - copied).ToString();
        }

        private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$';

        private static readonly HashSet<string> UnicodeIntroducers = new(StringComparer.OrdinalIgnoreCase) { "_utf8mb4", "_utf8mb3", "_utf8", "N" };

        [GeneratedRegex(@"(?<![A-Za-z0-9_$])(_[A-Za-z0-9]+|[Nn])\s*\z", RegexOptions.CultureInvariant)]
        private static partial Regex Introducer();

        [GeneratedRegex(@"\G_[A-Za-z0-9]+\s*(0x|0b|[xXbB]')", RegexOptions.CultureInvariant)]
        private static partial Regex IntroducedBytes();

        [GeneratedRegex("x[0-9A-F]{2}", RegexOptions.CultureInvariant)]
        private static partial Regex LooksLikeBytes();

        // ---- A new table ----

        // targetCollations: every collation the target has. sameDatabase: the source's own database on the source's own server.
        internal static MySqlCopyPlan Create(MySqlCopyTable source, MySqlServerInfo target, IReadOnlySet<string> targetCollations, bool sameDatabase)
        {
            var notes = new List<string>();
            var lines = new List<string>();
            var writes = new List<MySqlCopyWrite>();
            var otherCollation = new List<string>();
            var otherJson = new List<string>();
            var noSrid = new List<string>();
            var noSequence = new List<string>();
            var generatedNullable = new List<string>();
            var zoned = new List<string>();

            // The expression for the new table (ExpressionForMariaDb).
            string Carried(MySqlCopyColumn column, string expression)
            {
                if (source.Server.IsMariaDb)
                {
                    return IsShownRightByMariaDb(expression) ? expression
                        : throw Refused($"MariaDB doesn't show the definition of the column {Quote(column.Name)} as it is: it has a text with a character set before it, such as _utf8mb4'…', "
                            + "or one that looks like the bytes it shows for such a text. Make the table yourself and copy into it.");
                }
                return !target.IsMariaDb ? expression
                    : ExpressionForMariaDb(expression) ?? throw Refused($"MariaDB wouldn't read a text in the definition of the column {Quote(column.Name)} as MySQL does, and the app can't write it "
                        + "another way for sure. Make the table on MariaDB yourself and copy into it.");
            }

            foreach (var column in source.Columns.Where(column => !column.Definition.IsRowPeriod))
            {
                if (TypeProblem(column, source.Server, target) is { } problem)
                {
                    throw Refused(problem);
                }

                var definition = column.Definition;
                var line = $"{Quote(column.Name)} {TypeText(column)}";
                if (column.CharacterSet is { } set)
                {
                    if (column.Collation is { } collation && targetCollations.Contains(collation))
                    {
                        // Left out when the table has it, as the source's own definition does.
                        line += collation == source.Info.Collation ? "" : $" CHARACTER SET {set} COLLATE {collation}";
                    }
                    else if (!targetCollations.Any(name => name.StartsWith(set + "_", StringComparison.Ordinal)))
                    {
                        throw Refused($"The column {Quote(column.Name)} has the character set {set}, which the target server doesn't have.");
                    }
                    else
                    {
                        line += $" CHARACTER SET {set}";
                        otherCollation.Add($"{Quote(column.Name)} ({column.Collation})");
                    }
                }

                if (definition.Generated is { } expression)
                {
                    // Unlike a default, which gets a note: the new table would compute another value for every row, without a word.
                    if (HasQuestionMarkInText(expression))
                    {
                        throw Refused($"The definition of the column {Quote(column.Name)} has a ? inside a text, which the server may show instead of an emoji and similar characters: "
                            + "the new table could compute another text. Make the table yourself and copy into it.");
                    }
                    line += $" GENERATED ALWAYS AS {Carried(column, expression)} {(definition.IsStored ? "STORED" : "VIRTUAL")}";
                    // A virtual one is worked out by whoever reads it, as in the source.
                    if (definition.IsStored && MayDependOnTimeZone(column, source))
                    {
                        zoned.Add(Quote(column.Name));
                    }
                }
                if (!column.IsNullable && definition.Generated is not null && target.IsMariaDb)
                {
                    // MariaDB's grammar has no NOT NULL there.
                    if (!source.Server.IsMariaDb)
                    {
                        generatedNullable.Add(Quote(column.Name));
                    }
                }
                else
                {
                    // NULL is written out: a timestamp without it can be NOT NULL.
                    line += column.IsNullable ? definition.Generated is null ? " NULL" : "" : " NOT NULL";
                }
                if (definition.Default is { } value)
                {
                    if (!sameDatabase && value.Contains("nextval(", StringComparison.OrdinalIgnoreCase))
                    {
                        noSequence.Add(Quote(column.Name));
                    }
                    else
                    {
                        // A default that is one text, not an expression with texts in it, both servers show as it is.
                        var carried = value.StartsWith('\'') && value.EndsWith('\'') ? value : Carried(column, value);
                        line += " DEFAULT " + (source.Server.IsMariaDb && !target.IsMariaDb ? MySqlDefault(carried, column) : carried);
                    }
                }
                if (definition.OnUpdate is { } onUpdate)
                {
                    line += " ON UPDATE " + onUpdate;
                }
                if (column.Edit.IsAutoIncrement)
                {
                    line += " AUTO_INCREMENT";
                }
                if (definition.IsInvisible)
                {
                    line += " INVISIBLE";
                }
                if (definition.Srid is { } srid)
                {
                    if (target.IsMariaDb)
                    {
                        noSrid.Add(Quote(column.Name));
                    }
                    else
                    {
                        line += " SRID " + srid;
                    }
                }
                if (definition.Comment is { } comment)
                {
                    line += " COMMENT " + comment;
                }
                if (definition.IsJson)
                {
                    if (target.IsMariaDb)
                    {
                        line += $" CHECK (json_valid({Quote(column.Name)}))";
                    }
                    else
                    {
                        otherJson.Add(Quote(column.Name));
                    }
                }
                lines.Add(line);

                if (!column.IsGenerated)
                {
                    // Into a column of the same definition.
                    writes.Add(Write(column, column, target));
                }
            }

            var key = Key(source, notes);
            if (key.Count > 0)
            {
                lines.Add($"PRIMARY KEY ({string.Join(",", key.Select(part => part.Text))})");
            }
            if (source.Columns.FirstOrDefault(column => column.Edit.IsAutoIncrement) is { } number
                && (key.Count == 0 || !key[0].Name.Equals(number.Name, StringComparison.OrdinalIgnoreCase)))
            {
                // InnoDB wants an index that begins with it.
                lines.Add($"KEY ({Quote(number.Name)})");
                notes.Add($"The new table has an index on {Quote(number.Name)}, because an auto-increment column needs one.");
            }

            notes.InsertRange(0, NotMade(source) is { Length: > 0 } notMade ? [$"The new table doesn't have these of the source's: {notMade}."] : []);
            AddNote(notes, source.Columns.Where(column => column.HasUnclearMembers || Unclear(column.Definition.Default)).Select(column => Quote(column.Name)).ToList(),
                "The definition of {0} has a ?, which the servers also show instead of an emoji and similar characters. If it was one, the new table has a ? there.");
            AddNote(notes, otherCollation, "The target server doesn't have the collation of {0}: there the new table uses its character set's default, and may sort and compare differently.");
            AddNote(notes, otherJson, "MariaDB keeps json as text, so {0} is longtext in the new table.");
            AddNote(notes, noSrid, "MariaDB can't fix the SRID of {0} in the column. The values keep theirs.");
            AddNote(notes, noSequence, "{0} takes its default from a sequence, which isn't copied: in the new table it has no default.");
            AddNote(notes, generatedNullable, "The generated column {0} is not marked NOT NULL in the new table, which MariaDB doesn't allow.");
            if (source.Server.IsMariaDb != target.IsMariaDb)
            {
                AddNote(notes, Generated(source).Select(Quote).ToList(),
                    "The new table computes the generated column {0} itself, and MySQL and MariaDB can compute some expressions differently.");
            }
            AddNote(notes, zoned, "The new table computed the stored generated column {0} itself, in UTC. It has to do with dates or times: "
                + "where the result depends on the time zone, it can differ from the source's.");
            if (source.Definition.IsEncrypted)
            {
                notes.Add("The source is encrypted on its server's disk. The new table is only when its server encrypts every table.");
            }
            if (!source.CanRollBack)
            {
                notes.Add($"The new table uses the storage engine InnoDB; the source uses {source.Info.Engine ?? "another one"}.");
            }

            var options = " ENGINE=InnoDB";
            if (source.Info.Collation is { } tableCollation && targetCollations.Contains(tableCollation))
            {
                options += $" DEFAULT CHARACTER SET {tableCollation.Split('_')[0]} COLLATE {tableCollation}";
            }
            if (source.Definition.NextAutoIncrement is { } next)
            {
                options += " AUTO_INCREMENT=" + next;
            }
            if (source.Definition.Comment is { } tableComment)
            {
                options += " COMMENT=" + tableComment;
            }
            var columns = string.Join(",\n  ", lines);
            // In UTC whatever the columns are: a timestamp's default is a text in the session's zone too.
            return new MySqlCopyPlan(writes, [], notes, InUtc: true, [], name => $"CREATE TABLE {Quote(name)} (\n  {columns}\n){options}",
                Generated(source), !HasQuotedName(source));
        }

        private static List<string> Generated(MySqlCopyTable table)
            => table.Columns.Where(column => column.Definition.Generated is not null).Select(column => column.Name).ToList();

        private static bool HasQuotedName(MySqlCopyTable table) => table.Columns.Any(column => column.Name.AsSpan().IndexOfAny('\'', '`') >= 0);

        // The primary key that the new table can have.
        private static IReadOnlyList<MySqlKeyPart> Key(MySqlCopyTable source, List<string> notes)
        {
            if (source.Definition.PrimaryKey.Any(part => part.HasPeriod))
            {
                notes.Add("The new table has no primary key: the source's uses a period (WITHOUT OVERLAPS).");
                return [];
            }
            // A table with history that names its period columns has the row's end in the key. Without old rows the rest is a key.
            var period = source.Columns.Where(column => column.Definition.IsRowPeriod).Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return source.Definition.PrimaryKey.Where(part => !period.Contains(part.Name)).ToList();
        }

        private static string NotMade(MySqlCopyTable source)
        {
            var definition = source.Definition;
            var checks = definition.Checks.Select(Quote)
                .Concat(source.Columns.Where(column => column.Definition.HasCheck).Select(column => "of " + Quote(column.Name))).ToList();
            var parts = new List<string>();
            void Add(string what, IReadOnlyCollection<string> names)
            {
                if (names.Count > 0)
                {
                    parts.Add($"{what} {string.Join(", ", names)}");
                }
            }
            Add("unique constraints", definition.UniqueKeys.Select(Quote).ToList());
            Add("indexes", definition.Indexes.Select(Quote).ToList());
            Add("foreign keys", definition.ForeignKeys.Select(Quote).ToList());
            Add("check constraints", checks);
            Add("triggers", source.Triggers.Select(Quote).ToList());
            Add("columns of the row's period", source.Columns.Where(column => column.Definition.IsRowPeriod).Select(column => Quote(column.Name)).ToList());
            if (definition.HasHistory)
            {
                parts.Add("the history of its rows (system versioning)");
            }
            else if (definition.HasPeriod)
            {
                parts.Add("its period");
            }
            if (definition.IsPartitioned)
            {
                parts.Add("partitions");
            }
            return string.Join("; ", parts);
        }

        private static string? TypeProblem(MySqlCopyColumn column, MySqlServerInfo source, MySqlServerInfo target)
        {
            var name = Quote(column.Name);
            if (column.Definition.Unknown is { } word)
            {
                return $"The column {name} has something in its definition that the app doesn't know: {word}.";
            }
            if (column.Kind == MySqlEditKind.Other)
            {
                return $"The column {name} has the type {column.DataType}, which the app can't copy yet.";
            }
            return column.Kind == MySqlEditKind.Typed && !target.IsMariaDb || column.DataType == "vector" && !target.HasVectors
                ? $"The column {name} has the type {column.DataType}, which {target.ProductName} doesn't have."
                : null;
        }

        private static bool Unclear(string? sql) => sql?.Contains('?') == true;

        private static string TypeText(MySqlCopyColumn column)
            // MySQL's own name for it; both servers know this one.
            => column.DataType == "geomcollection" ? "geometrycollection" : column.ColumnType;

        // MySQL takes a function as a default only in brackets, except CURRENT_TIMESTAMP, and for the text and blob types any value.
        private static string MySqlDefault(string value, MySqlCopyColumn column)
        {
            if (value.StartsWith('(') || value.Equals("NULL", StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
            var isLong = column.DataType.EndsWith("text", StringComparison.Ordinal) || column.DataType.EndsWith("blob", StringComparison.Ordinal) || column.Kind == MySqlEditKind.Spatial;
            var isLiteral = value.EndsWith('\'') || decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
            var isNow = value.StartsWith("current_timestamp(", StringComparison.OrdinalIgnoreCase) && column.Kind is MySqlEditKind.DateTime or MySqlEditKind.Timestamp;
            return !isLong && (isLiteral || isNow) ? value : $"({value})";
        }

        // ---- An existing table ----

        internal static MySqlCopyPlan Append(MySqlCopyTable source, MySqlCopyTable target)
        {
            if (!target.CanRollBack)
            {
                throw Refused($"The table {target.Name} uses the storage engine {target.Info.Engine ?? "unknown"}, which can't undo a copy that fails half-way. Copy into a new table instead.");
            }

            var writes = new List<MySqlCopyWrite>();
            var skipped = new List<string>();
            var misfits = new List<string>();
            // The servers compare column names without case. A generated column of the source has values, so it is copied.
            foreach (var column in source.Columns)
            {
                if (target.Columns.FirstOrDefault(other => other.Name.Equals(column.Name, StringComparison.OrdinalIgnoreCase)) is not { IsGenerated: false } match)
                {
                    skipped.Add(column.Name);
                }
                else if (!Fits(column, match))
                {
                    misfits.Add($"{Quote(column.Name)} {Described(column)} into {Described(match)}");
                }
                else
                {
                    writes.Add(Write(column, match, target.Server));
                }
            }
            if (misfits.Count > 0)
            {
                throw Refused($"Some values could change on the way: {string.Join(", ", misfits)}. Change the target's columns, or copy into a new table.");
            }
            if (writes.Count == 0)
            {
                throw Refused("The two tables have no column names in common, so there is nothing to copy.");
            }

            var notes = new List<string>();
            if (target.Triggers.Count > 0)
            {
                notes.Add($"The target's triggers ({string.Join(", ", target.Triggers.Select(Quote))}) ran for the new rows, and may have changed them or other tables.");
            }
            else if (target.HidesTriggers)
            {
                notes.Add($"If {target.Name} has triggers, they ran for the new rows and may have changed them. MySQL shows triggers only to a user with the privilege TRIGGER.");
            }

            var written = writes.Select(write => write.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var filled = Filled(target, written);
            if (filled.InUtc && UsesTheTimeZone(target, written) is { } what)
            {
                notes.Add($"The copy ran in UTC, because it writes timestamps. If {what} use the current time or a timestamp, they have it in UTC.");
            }
            return new MySqlCopyPlan(writes, skipped, notes, filled.InUtc, filled.Fills, null, filled.Computed, filled.AreShortNamesSure);
        }

        // What of an existing table may get another time when rows with these columns are written in UTC: "the triggers and the columns
        // that the server fills (`a`, `b`)". Null: nothing.
        internal static string? UsesTheTimeZone(MySqlCopyTable target, IReadOnlySet<string> written)
        {
            var others = target.Columns.Where(column => !written.Contains(column.Name)).Where(column => column.Kind != MySqlEditKind.Timestamp && column.Definition.Default is { } value && !IsNow(value) && value.Contains('(')
                    || column.Definition is { IsStored: true, Generated: not null })
                .Select(column => Quote(column.Name)).ToList();
            return others.Count == 0 ? (target.Triggers.Count == 0 ? null : "the triggers")
                : (target.Triggers.Count == 0 ? "" : "the triggers and ") + "the columns that the server fills (" + string.Join(", ", others) + ")";
        }

        // What an existing table fills itself when a copy or an import adds rows with these columns.
        // A timestamp needs a session in UTC: in the zone of the server the hour that comes twice in autumn would be ambiguous.
        // But what the target fills in itself would then be in UTC too. For a DEFAULT CURRENT_TIMESTAMP of a datetime, we
        // give the local time ourselves, read before the zone changes (KeepNowSql). A trigger or another default can't be helped.
        internal static MySqlFilledColumns Filled(MySqlCopyTable target, IReadOnlySet<string> written)
        {
            var inUtc = target.Columns.Any(column => column.Kind == MySqlEditKind.Timestamp && written.Contains(column.Name));
            var fills = inUtc ? target.Columns.Where(column => !written.Contains(column.Name) && column.Kind == MySqlEditKind.DateTime && IsNow(column.Definition.Default))
                .Select(column => (column.Name, LocalNow(column.Edit.Precision))).ToList() : [];
            // What the server computes as it takes a row, and may round with a note (MySqlRowWriter).
            var computed = target.Columns.Where(column => !written.Contains(column.Name) && fills.All(fill => !fill.Name.Equals(column.Name, StringComparison.OrdinalIgnoreCase))
                    && (column.Definition.Generated is not null || IsExpression(column.Definition.Default)))
                .Select(column => column.Name).ToList();
            return new MySqlFilledColumns(inUtc, fills, computed, target.Triggers.Count == 0 && !target.HidesTriggers && !HasQuotedName(target));
        }

        // (now()), current_timestamp(). A literal is rounded once, as the table is made, and notes nothing later.
        private static bool IsExpression(string? value) => value is not null && !value.StartsWith('\'') && value.Contains('(');

        // CURRENT_TIMESTAMP, CURRENT_TIMESTAMP(3), current_timestamp().
        private static bool IsNow(string? value) => value is not null && value.StartsWith("current_timestamp", StringComparison.OrdinalIgnoreCase);

        // NOW(6) as text. Cut, as NOW(n) is, not rounded.
        private const string NowVariable = "@mdbnav_now";
        internal const string KeepNowSql = $"SET {NowVariable} = CAST(NOW(6) AS CHAR)";
        private static string LocalNow(int digits) => string.Create(CultureInfo.InvariantCulture, $"LEFT({NowVariable}, {(digits == 0 ? 19 : 20 + digits)})");

        // "decimal(10,4)"; with the character set when there is one: that can be the reason.
        private static string Described(MySqlCopyColumn column) => column.CharacterSet is { } set ? $"{column.ColumnType} ({set})" : column.ColumnType;

        // Whether every value of the source column is the same value in the target column, or an error of the server. Only what gives
        // neither an error nor a warning has to be known here; but whatever isn't listed is refused.
        internal static bool Fits(MySqlCopyColumn source, MySqlCopyColumn target)
            => (!source.HasByteMembers && !target.HasByteMembers || HasSameBytes(source, target)) && FitsByType(source, target);

        // Members that are bytes: the catalogs don't always show enough of them to compare two lists, so only the very same type
        // does, and only where the same text means the same bytes.
        private static bool HasSameBytes(MySqlCopyColumn source, MySqlCopyColumn target)
        {
            static bool IsUtf8OrBinary(MySqlCopyColumn column) => column.CharacterSet is "binary" or "utf8mb3" or "utf8mb4";
            return source.ColumnType == target.ColumnType
                && (source.CharacterSet == target.CharacterSet || IsUtf8OrBinary(source) && IsUtf8OrBinary(target));
        }

        private static bool FitsByType(MySqlCopyColumn source, MySqlCopyColumn target) => (source.Kind, target.Kind) switch
        {
            // Out of range is an error.
            (MySqlEditKind.Integer, MySqlEditKind.Integer or MySqlEditKind.Decimal) => true,
            (MySqlEditKind.Decimal, MySqlEditKind.Decimal) => target.Edit.Scale >= source.Edit.Scale,
            // A double into a float loses digits, and so does a float(M,D).
            (MySqlEditKind.Float, MySqlEditKind.Float or MySqlEditKind.Double) or (MySqlEditKind.Double, MySqlEditKind.Double)
                => target.Edit.FixedDecimals is null || target.ColumnType == source.ColumnType,
            (MySqlEditKind.Bit, MySqlEditKind.Bit) or (MySqlEditKind.Year, MySqlEditKind.Year) or (MySqlEditKind.Date, MySqlEditKind.Date or MySqlEditKind.DateTime) => true,
            // Not between datetime and timestamp: one is a wall clock's time, the other a moment.
            (MySqlEditKind.DateTime, MySqlEditKind.DateTime) or (MySqlEditKind.Timestamp, MySqlEditKind.Timestamp) or (MySqlEditKind.Time, MySqlEditKind.Time)
                => target.Edit.Precision >= source.Edit.Precision,
            // A char loses the blanks at a value's end; a char's own values have none, nor have an enum's or a set's.
            (MySqlEditKind.Text, MySqlEditKind.Text) => IsConvertible(source, target) && (target.DataType != "char" || source.DataType == "char"),
            (MySqlEditKind.Enum or MySqlEditKind.Set, MySqlEditKind.Text) => IsConvertible(source, target),
            // By their number, so the same members must have the same numbers. More at the end do no harm.
            (MySqlEditKind.Enum, MySqlEditKind.Enum) or (MySqlEditKind.Set, MySqlEditKind.Set)
                => IsConvertible(source, target) && target.Edit.Members.Take(source.Edit.Members.Count).SequenceEqual(source.Edit.Members, StringComparer.Ordinal),
            // MySQL's json as it writes it. A text into a json isn't: MySQL sorts the members and drops doubled ones.
            (MySqlEditKind.Json, MySqlEditKind.Json) => true,
            (MySqlEditKind.Json, MySqlEditKind.Text) => target.CharacterSet == "utf8mb4" && target.DataType != "char",
            (MySqlEditKind.Typed, MySqlEditKind.Typed) => target.DataType == source.DataType,
            // MariaDB's vector is a Binary here.
            _ when source.DataType == "vector" || target.DataType == "vector" => target.ColumnType == source.ColumnType,
            // A binary(n) fills a shorter value with zeros.
            (MySqlEditKind.Binary, MySqlEditKind.Binary) => target.DataType != "binary" || target.ColumnType == source.ColumnType,
            (MySqlEditKind.Spatial, MySqlEditKind.Spatial) => target.DataType == "geometry" || TypeText(target) == TypeText(source),
            _ => false
        };

        // Character sets in which two codes are the same Unicode character, or a code is none, but the server converts them without
        // an error. Found by converting every code of every character set on both servers.
        private static readonly HashSet<string> Ambiguous = new(StringComparer.OrdinalIgnoreCase) { "armscii8", "big5", "cp932", "eucjpms", "sjis", "tis620", "ujis" };

        // Everything else that can't be converted is an error.
        private static bool IsConvertible(MySqlCopyColumn source, MySqlCopyColumn target)
            => source.CharacterSet == target.CharacterSet
                || source.CharacterSet is { } from && target.CharacterSet is { } to && !Ambiguous.Contains(from) && !Ambiguous.Contains(to);

        // ---- The values ----

        private static MySqlCopyWrite Write(MySqlCopyColumn source, MySqlCopyColumn target, MySqlServerInfo server)
        {
            var name = source.Edit.Quoted;
            var isNumbered = source.Kind is MySqlEditKind.Enum or MySqlEditKind.Set && target.Kind == source.Kind
                && !source.HasUnclearMembers && !target.HasUnclearMembers;
            // The same character set: its own bytes, which no conversion touches.
            var set = source.CharacterSet == target.CharacterSet ? null
                // MySQL warns of its old name, and it is a part of the new one.
                : source.CharacterSet == "utf8mb3" ? "utf8mb4" : source.CharacterSet;
            var (select, form) = source.Kind switch
            {
                MySqlEditKind.Integer or MySqlEditKind.Decimal => ($"CAST({name} AS CHAR)", MySqlValueForm.Number),
                // Not + 0, which is -1 for a set of 64 members.
                MySqlEditKind.Bit => ($"CAST(CAST({name} AS UNSIGNED) AS CHAR)", MySqlValueForm.Number),
                MySqlEditKind.Enum or MySqlEditKind.Set when isNumbered => ($"CAST(CAST({name} AS UNSIGNED) AS CHAR)", MySqlValueForm.Number),
                // The server sends a float column with six digits, and a double(M,D) with so many that the driver reads some as the
                // number next to them (2.10j). Not as a char: MySQL cuts that to 22 characters, which rounds long numbers.
                MySqlEditKind.Float or MySqlEditKind.Double => ($"CAST({name} AS DOUBLE)", MySqlValueForm.Double),
                // As a number, which no time zone touches: the session's zone is the one in which virtual columns are read, and in a
                // zone with summer time a text would be the same for two moments of autumn.
                MySqlEditKind.Timestamp => ($"CAST(UNIX_TIMESTAMP({name}) AS CHAR)", MySqlValueForm.Timestamp),
                MySqlEditKind.Year or MySqlEditKind.Date or MySqlEditKind.DateTime or MySqlEditKind.Time or MySqlEditKind.Typed
                    => ($"CAST({name} AS CHAR)", MySqlValueForm.Text),
                MySqlEditKind.Json => ($"CAST(CAST({name} AS CHAR) AS BINARY)", MySqlValueForm.Bytes),
                _ => ($"CAST({name} AS BINARY)", MySqlValueForm.Bytes)
            };
            var isMySqlJson = source.Kind == MySqlEditKind.Json && target.Kind == MySqlEditKind.Json && !server.IsMariaDb;
            if (source.Kind == MySqlEditKind.Json)
            {
                // MySQL makes no json from bytes. Everywhere else they are the text.
                set = isMySqlJson ? "utf8mb4" : null;
            }
            var size = source.Kind == MySqlEditKind.Json ? $"JSON_STORAGE_SIZE({name})"
                // Not LENGTH, which counts characters in MariaDB's ORACLE mode.
                : form == MySqlValueForm.Bytes ? $"OCTET_LENGTH({name})"
                : null;
            return new MySqlCopyWrite(source.Name, target.Name, select, form, form == MySqlValueForm.Bytes ? set : null, size,
                RefusesNull: source.IsNullable && !target.IsNullable, IsNotNull: !source.IsNullable, IsEnumNumber: isNumbered && source.Kind == MySqlEditKind.Enum, isMySqlJson,
                IsJsonText: source.Kind == MySqlEditKind.Json, MaxBytes: source.Kind is MySqlEditKind.Json or MySqlEditKind.Spatial ? long.MaxValue : source.OctetLength ?? 65535);
        }

        // UNIX_TIMESTAMP's text as the moment in UTC, with its full fraction. 0 is the zero timestamp: a real one starts at
        // 1970-01-01 00:00:01. A decimal keeps every digit; a double would not.
        internal static string UtcText(string seconds)
        {
            var value = decimal.Parse(seconds, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            return value == 0 ? "0000-00-00 00:00:00"
                : DateTime.UnixEpoch.AddTicks((long)(value * TimeSpan.TicksPerSecond)).ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
        }

        // The rows of the source. When the long values of a row are more than maxRowBytes together, they are NULL and the last column
        // says how much they are, so that neither the server nor the app has to hold them. Without that, MariaDB gives NULL for a
        // CAST that is longer than max_allowed_packet, with only a warning.
        internal static string Select(MySqlCopyPlan plan, string table, long maxRowBytes)
        {
            var size = Size(plan, maxRowBytes);
            var values = plan.Writes.Select(write => !IsSized(write, maxRowBytes) ? write.Select
                : string.Create(CultureInfo.InvariantCulture, $"IF({size} <= {maxRowBytes}, {write.Select}, NULL)"));
            return $"SELECT {string.Join(", ", values)}, {size ?? "0"} FROM {Quote(table)}";
        }

        // A column of at most 64 KB can't make a row too long by itself, but be longer than a small max_allowed_packet.
        private static bool IsSized(MySqlCopyWrite write, long maxRowBytes) => write.Size is not null && (write.MaxBytes > 65535 || write.MaxBytes > maxRowBytes);

        private static string? Size(MySqlCopyPlan plan, long maxRowBytes)
        {
            var sizes = plan.Writes.Where(write => IsSized(write, maxRowBytes)).Select(write => $"IFNULL({write.Size}, 0)").ToList();
            return sizes.Count == 0 ? null : string.Join(" + ", sizes);
        }

        // Whether MySQL may read a number in its own json text as the one next to it (measured: about one in ten of these, none of
        // the others): one with an exponent, with more than 15 digits, or a whole one beyond 64 bits. Or writes it otherwise: 1.10, which
        // only a DECIMAL inside a json has, becomes 1.1.
        internal static bool HasUnsafeNumber(ReadOnlySpan<byte> json)
        {
            var inText = false;
            for (var i = 0; i < json.Length; i++)
            {
                if (inText)
                {
                    if (json[i] == '\\')
                    {
                        i++;
                    }
                    else if (json[i] == '"')
                    {
                        inText = false;
                    }
                }
                else if (json[i] == '"')
                {
                    inText = true;
                }
                else if (json[i] == '-' || char.IsAsciiDigit((char)json[i]))
                {
                    var start = i;
                    while (i < json.Length && (char.IsAsciiDigit((char)json[i]) || json[i] is (byte)'-' or (byte)'+' or (byte)'.' or (byte)'e' or (byte)'E'))
                    {
                        i++;
                    }
                    var number = json[start..i--];
                    if (number.IndexOfAny((byte)'.', (byte)'e', (byte)'E') < 0
                        ? !long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) && !ulong.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                        : number.IndexOfAny((byte)'e', (byte)'E') >= 0 || number.Length - number.Count((byte)'-') - number.Count((byte)'.') > 15
                            || number[^1] == (byte)'0' && number[^2] != (byte)'.')
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        internal static string UnsafeJsonNote(IEnumerable<string> columns)
            => $"MySQL reads some numbers with more than 15 digits or an exponent in json as the number next to them, and drops zeros at the end (1.10). {string.Join(", ", columns.Select(Quote))} has such numbers, so a few may differ in their last digits.";

        // ---- Texts ----

        private static void AddNote(List<string> notes, List<string> names, string text)
        {
            if (names.Count > 0)
            {
                notes.Add(string.Format(CultureInfo.InvariantCulture, text, string.Join(", ", names)));
            }
        }

        private static InvalidScriptException Refused(string text) => new(text);
    }
}

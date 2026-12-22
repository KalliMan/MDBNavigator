using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using MySqlConnector;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // The table row of the catalog query (MySqlTableEditor): the session's settings and the table's engine.
    internal sealed class MySqlEditTableRow
    {
        public string SqlMode { get; init; } = "";
        // "SYSTEM", an offset or a zone's name.
        public string TimeZone { get; init; } = "SYSTEM";
        public long MaxAllowedPacket { get; init; }
        public string? Engine { get; init; }
        // ENGINES.TRANSACTIONS: YES for InnoDB, NO for MyISAM, Aria, MEMORY, CSV, ARCHIVE, BLACKHOLE, MERGE; null when unknown.
        public string? Transactions { get; init; }
    }

    // One column of the primary key, from information_schema.STATISTICS.
    internal sealed class MySqlEditKeyRow
    {
        public string Name { get; init; } = "";
        public long Position { get; init; }
    }

    // The table being edited, from its catalog rows.
    internal sealed class MySqlEditTable
    {
        internal MySqlEditTable(string name, MySqlEditTableRow table, IReadOnlyList<MySqlEditColumnRow> columns, IReadOnlyList<MySqlEditKeyRow> key, bool isMariaDb)
        {
            Name = name;
            SqlMode = table.SqlMode;
            TimeZone = table.TimeZone;
            MaxAllowedPacket = table.MaxAllowedPacket;
            // The catalog's own names on both sides: MariaDB's hidden row_end of a table with history is in no list of columns,
            // but it isn't in STATISTICS either.
            var positions = key.ToDictionary(k => k.Name, k => (int)k.Position, StringComparer.Ordinal);
            Columns = columns.Select(row => new MySqlEditColumn(row, positions.TryGetValue(row.Name, out var position) ? position : null, isMariaDb)).ToList();
            ByName = Columns.ToDictionary(column => column.Name, StringComparer.Ordinal);
            KeyColumns = Columns.Where(column => column.Column.KeyPosition is not null).OrderBy(column => column.Column.KeyPosition).ToList();
            var hidden = key.FirstOrDefault(k => !ByName.ContainsKey(k.Name));
            ReadOnlyReason = Columns.Count == 0 ? "This user may see none of the table's columns, so there is nothing to show or change here."
                : table.Transactions != "YES"
                    ? $"The table's storage engine, {table.Engine ?? "unknown"}, can't roll changes back, so its rows can't be changed here: Apply saves all changes or none."
                : hidden is not null
                    ? $"The primary key column \"{hidden.Name}\" is hidden from this user, so a row can't be told from the others and can't be changed here."
                : KeyColumns.FirstOrDefault(column => column.KeyProblem is not null) is { } problem
                    ? $"The primary key column \"{problem.Name}\" {problem.KeyProblem}, so a row can't be told from the others and can't be changed here."
                : null;
        }

        internal string Name { get; }
        internal string Quoted => Quote(Name);
        internal string SqlMode { get; }
        // The session's own.
        internal string TimeZone { get; }
        internal long MaxAllowedPacket { get; }
        internal IReadOnlyList<MySqlEditColumn> Columns { get; }
        internal IReadOnlyDictionary<string, MySqlEditColumn> ByName { get; }
        // In key order.
        internal IReadOnlyList<MySqlEditColumn> KeyColumns { get; }
        // Why the rows can't be changed although the table has a primary key, or when it has none for another reason; null when
        // they can, or when only the key is missing.
        internal string? ReadOnlyReason { get; }
        internal bool IsEditable => KeyColumns.Count > 0 && ReadOnlyReason is null;
    }

    // InUtc: it writes or compares a timestamp value, so it must run with time_zone = MySqlTableEdits.Utc.
    internal sealed record MySqlEditStatement(int ChangeIndex, TableChangeKind Kind, string Sql, IReadOnlyList<MySqlParameter> Parameters, bool InUtc);

    // Turns a list of changes into statements: with parameters (what Apply runs) or with literals (the review script). Both come
    // from the same code and differ only in how a free text is written. Pure, so it has unit tests.
    internal static class MySqlTableEdits
    {
        // ---- Validation: PostgresTableEditor's rules and words, and those for the values ----

        // Throws InvalidScriptException for a change that can't be made as asked.
        internal static void Validate(MySqlEditTable table, IReadOnlyList<TableChange> changes)
        {
            if (!table.IsEditable)
            {
                throw new InvalidScriptException(table.ReadOnlyReason ?? "The table has no primary key, so its rows can't be changed here.");
            }

            for (var i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                var prefix = Prefix(i);

                if (change.Kind == TableChangeKind.Insert)
                {
                    if (change.Key is not null)
                    {
                        throw new InvalidScriptException(prefix + "a key is only for updates and deletes.");
                    }
                }
                else
                {
                    if (change.Key is null)
                    {
                        throw new InvalidScriptException(prefix + "an update or delete needs the row's key.");
                    }
                    if (change.Key.Count != table.KeyColumns.Count)
                    {
                        throw new InvalidScriptException(prefix + $"the key has {change.Key.Count} values, the table's key has {table.KeyColumns.Count}.");
                    }
                    // A primary key value is never NULL, so a missing one is a mistake in the request.
                    if (change.Key.Any(v => v is null))
                    {
                        throw new InvalidScriptException(prefix + "a key value can't be missing.");
                    }
                    for (var k = 0; k < change.Key.Count; k++)
                    {
                        _ = Loaded(i, table.KeyColumns[k], change.Key[k]);
                    }
                }

                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var cell in change.Cells)
                {
                    if (!table.ByName.TryGetValue(cell.Column, out var column))
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" does not exist.");
                    }
                    if (column.Column.ReadOnly is { } reason)
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" can't be changed ({ReasonInWords(reason)}).");
                    }
                    if (!seen.Add(cell.Column))
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" appears twice.");
                    }
                    // Also in strict mode MariaDB takes a NULL for a timestamp as "now", and in an insert any server takes one for an
                    // auto-increment column as "the next number". A column the insert should fill is left out of it.
                    if (cell.Value is null && !column.Column.IsNullable)
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" doesn't allow NULL.");
                    }
                    if (cell.Value is not null && MySqlEditValue.Read(column, cell.Value).Problem is { } problem)
                    {
                        throw NotAsTyped(i, column, problem);
                    }
                    if (change.Kind == TableChangeKind.Update && cell.Original is not null)
                    {
                        _ = Loaded(i, column, cell.Original);
                    }
                }

                if (change.Kind == TableChangeKind.Update && change.Cells.Count == 0)
                {
                    throw new InvalidScriptException(prefix + "an update must change at least one column.");
                }
                if (change.Kind == TableChangeKind.Update)
                {
                    RefuseSkippedJson(table, change, i);
                }
                if (change.Kind == TableChangeKind.Delete && change.Cells.Count > 0)
                {
                    throw new InvalidScriptException(prefix + "a delete has no column values.");
                }
            }

            RefuseTakenKeys(table, changes);
            RefuseTooLarge(table, Statements(table, changes, literals: false));
        }

        private static string Prefix(int changeIndex) => string.Create(CultureInfo.InvariantCulture, $"Change {changeIndex + 1}: ");

        private static InvalidScriptException NotAsTyped(int changeIndex, MySqlEditColumn column, string problem)
            => new(Prefix(changeIndex) + $"the value for \"{column.Name}\" can't be saved as it was typed: {problem}.");

        private static string ReasonInWords(ColumnReadOnlyReason reason) => reason switch
        {
            ColumnReadOnlyReason.Generated => "the database computes it",
            ColumnReadOnlyReason.Unsupported => "values of its type are not edited here",
            _ => "it is binary data"
        };

        // A value as it was loaded. A text is compared as it is: an enum or a set can hold '' where an invalid value was stored.
        private static string Loaded(int changeIndex, MySqlEditColumn column, string value)
        {
            if (column.Kind is MySqlEditKind.Text or MySqlEditKind.Enum or MySqlEditKind.Set or MySqlEditKind.Json or MySqlEditKind.Typed)
            {
                return value;
            }
            return MySqlEditValue.Read(column, value).Text
                ?? throw new InvalidScriptException(Prefix(changeIndex) + $"the loaded value of \"{column.Name}\" isn't one this column can have.");
        }

        // A change that MySQL would not carry out, without an error (MySqlEditValue.IsSkippedJson). It does when another cell of the
        // row changes too.
        private static void RefuseSkippedJson(MySqlEditTable table, TableChange change, int changeIndex)
        {
            string? skipped = null;
            foreach (var cell in change.Cells)
            {
                var column = table.ByName[cell.Column];
                if (column.Kind == MySqlEditKind.Json && cell is { Value: { } typed, Original: { } loaded } && MySqlEditValue.IsSkippedJson(loaded, typed))
                {
                    skipped ??= column.Name;
                }
                else if ((cell.Value is null ? null : MySqlEditValue.Read(column, cell.Value).Text) != (cell.Original is null ? null : Loaded(changeIndex, column, cell.Original)))
                {
                    return;
                }
            }
            if (skipped is not null)
            {
                throw new InvalidScriptException(Prefix(changeIndex) + $"MySQL would not save the new value for \"{skipped}\": to its JSON it is equal to the one that is there "
                    + "(1 and 1.0 are the same number). Apply another value first, then this one.");
            }
        }

        // An update that gives its row the key another updated row was loaded with. While both rows are there, the primary key
        // refuses it. But when someone else has deleted the other row, it goes through, and the other update would then find
        // this row under its key. So it is refused; one after the other they work. Keys are compared in the form Read gives
        // (1 and 01 are one number); texts as they are, which is how the exact comparison finds them; a uuid or an address as KeyForm
        // writes it, because MariaDB reads more than one spelling as the same one.
        private static void RefuseTakenKeys(MySqlEditTable table, IReadOnlyList<TableChange> changes)
        {
            var loadedKeys = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < changes.Count; i++)
            {
                if (changes[i].Kind == TableChangeKind.Update)
                {
                    loadedKeys.TryAdd(KeyText(table.KeyColumns.Select((column, k) => (column, Loaded(i, column, changes[i].Key![k])))), i);
                }
            }
            for (var i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                if (change.Kind != TableChangeKind.Update || !change.Cells.Any(cell => table.ByName[cell.Column].Column.KeyPosition is not null))
                {
                    continue;
                }
                var newKey = KeyText(table.KeyColumns.Select((column, k) =>
                    (column, change.Cells.FirstOrDefault(cell => cell.Column == column.Name) is { Value: { } value }
                        ? MySqlEditValue.Read(column, value).Text! : Loaded(i, column, change.Key![k]))));
                if (loadedKeys.TryGetValue(newKey, out var other) && other != i)
                {
                    throw new InvalidScriptException(Prefix(i) + string.Create(CultureInfo.InvariantCulture,
                        $"it gives the row the key of the row in change {other + 1}. Apply one of the two first, then the other."));
                }
            }
        }

        // The values' lengths keep ("ab", "c") and ("a", "bc") apart.
        private static string KeyText(IEnumerable<(MySqlEditColumn Column, string Text)> values)
            => string.Concat(values.Select(value => KeyForm(value.Column, value.Text))
                .Select(text => string.Create(CultureInfo.InvariantCulture, $"{text.Length}:{text}")));

        // A dotted IPv4 address, alone or at the end of an IPv6 one.
        private static readonly Regex DottedTail = new(@"[0-9]+(?:\.[0-9]+){3}\z", RegexOptions.CultureInvariant);

        // MariaDB's uuid: capitals or not, with hyphens anywhere or none. Its inet4 and inet6: parsed and written back. MariaDB reads
        // the parts of a dotted address as decimal also with zeros in front (010 is ten; .NET would read eight), and stores an IPv4
        // address in an inet6 column as ::ffff:1.2.3.4 (both measured). What isn't such a value is for the server to refuse.
        private static string KeyForm(MySqlEditColumn column, string text)
        {
            if (column.Kind != MySqlEditKind.Typed)
            {
                return text;
            }
            if (column.TypeName.Equals("uuid", StringComparison.OrdinalIgnoreCase))
            {
                return text.Replace("-", "").ToLowerInvariant();
            }
            var plain = DottedTail.Replace(text, match => string.Join('.', match.Value.Split('.').Select(part => part.TrimStart('0') is { Length: > 0 } number ? number : "0")));
            if (!IPAddress.TryParse(plain, out var address))
            {
                return text.ToLowerInvariant();
            }
            return (column.TypeName.Equals("inet6", StringComparison.OrdinalIgnoreCase) && address.AddressFamily == AddressFamily.InterNetwork
                ? address.MapToIPv6() : address).ToString();
        }

        // A statement larger than max_allowed_packet: the server stops reading it, and where something in between keeps the
        // connection open, the driver's write waits for ever (spec, "Errors, messages, editor"). The driver writes each parameter
        // as a literal, at most twice its UTF-8 bytes with the escapes. 1 KB for the packet's own parts.
        private static void RefuseTooLarge(MySqlEditTable table, IReadOnlyList<MySqlEditStatement> statements)
        {
            foreach (var statement in statements)
            {
                var bytes = Encoding.UTF8.GetByteCount(statement.Sql)
                    + statement.Parameters.Sum(parameter => 2L * Encoding.UTF8.GetByteCount((string)parameter.Value!) + 2);
                if (bytes > table.MaxAllowedPacket - 1024)
                {
                    throw new InvalidScriptException(Prefix(statement.ChangeIndex) + string.Create(CultureInfo.InvariantCulture,
                        $"the statement would be larger than this server takes in one piece (max_allowed_packet, {table.MaxAllowedPacket:N0} bytes)."));
                }
            }
        }

        // ---- Statements ----

        // Deletes, then updates, then inserts, each in the order the changes were given, so that deleting a row and adding one
        // with the same key works. Only after Validate.
        internal static IReadOnlyList<MySqlEditStatement> Statements(MySqlEditTable table, IReadOnlyList<TableChange> changes, bool literals)
        {
            var statements = new List<MySqlEditStatement>();
            foreach (var kind in new[] { TableChangeKind.Delete, TableChangeKind.Update, TableChangeKind.Insert })
            {
                for (var i = 0; i < changes.Count; i++)
                {
                    if (changes[i].Kind == kind)
                    {
                        var values = new Values(literals);
                        statements.Add(new MySqlEditStatement(i, kind, Statement(table, changes[i], i, values), values.Parameters, UsesTimestamp(table, changes[i])));
                    }
                }
            }
            return statements;
        }

        private static string Statement(MySqlEditTable table, TableChange change, int index, Values values)
        {
            string Assigned(CellChange cell)
            {
                var column = table.ByName[cell.Column];
                return cell.Value is null ? "NULL" : values.Add(column, MySqlEditValue.Read(column, cell.Value).Text!);
            }

            string Key() => string.Join(" AND ", table.KeyColumns.Select((column, k) =>
            {
                var loaded = Loaded(index, column, change.Key![k]);
                return MySqlEditValue.Equal(column, values.Add(column, loaded), loaded, key: true);
            }));

            // Each changed cell still has the value it was loaded with, so a cell someone else changed is not overwritten.
            string Unchanged(CellChange cell)
            {
                var column = table.ByName[cell.Column];
                if (cell.Original is null)
                {
                    return $"{column.Quoted} IS NULL";
                }
                var loaded = Loaded(index, column, cell.Original);
                return MySqlEditValue.Equal(column, values.Add(column, loaded), loaded, key: false);
            }

            switch (change.Kind)
            {
                case TableChangeKind.Delete:
                    return $"DELETE FROM {table.Quoted}\nWHERE {Key()};";
                case TableChangeKind.Update:
                    var set = string.Join(", ", change.Cells.Select(cell => $"{Quote(cell.Column)} = {Assigned(cell)}"));
                    return $"UPDATE {table.Quoted} SET {set}\nWHERE {Key()}\n  AND {string.Join("\n  AND ", change.Cells.Select(Unchanged))};";
                default:
                    return change.Cells.Count == 0
                        ? $"INSERT INTO {table.Quoted} () VALUES ();"
                        : $"INSERT INTO {table.Quoted} ({string.Join(", ", change.Cells.Select(cell => Quote(cell.Column)))})\n"
                            + $"VALUES ({string.Join(", ", change.Cells.Select(Assigned))});";
            }
        }

        // The values of one statement: free texts as literals (the script) or as parameters; the rest as MySqlEditValue.Inline.
        private sealed class Values
        {
            private readonly bool _literals;
            private readonly List<MySqlParameter> _parameters = [];

            internal Values(bool literals) => _literals = literals;

            internal IReadOnlyList<MySqlParameter> Parameters => _parameters;

            internal string Add(MySqlEditColumn column, string value)
            {
                if (!MySqlEditValue.IsFreeText(column.Kind))
                {
                    return MySqlEditValue.Inline(column, value);
                }
                if (_literals)
                {
                    return MySqlSqlLiteral.For(value);
                }
                var name = string.Create(CultureInfo.InvariantCulture, $"@p{_parameters.Count}");
                _parameters.Add(new MySqlParameter(name, value));
                return name;
            }
        }

        // ---- The session ----

        // The zone in which timestamps are loaded, written and compared: in a zone with daylight saving time two moments have
        // the same local text.
        internal const string Utc = "+00:00";

        // Whether a statement writes or compares a timestamp value, whose text depends on the session's time zone.
        private static bool UsesTimestamp(MySqlEditTable table, TableChange change)
            => (change.Key is not null && table.KeyColumns.Any(column => column.Kind == MySqlEditKind.Timestamp))
                || change.Cells.Any(cell => table.ByName[cell.Column].Kind == MySqlEditKind.Timestamp
                    && (cell.Value is not null || (change.Kind == TableChangeKind.Update && cell.Original is not null)));

        // The review script's user variable for the session's own zone.
        internal const string ZoneVariable = "@mdbnav_time_zone";

        // MariaDB's mode that reads '' as NULL.
        private const string EmptyIsNull = "EMPTY_STRING_IS_NULL";

        // The sql_mode an apply runs in: the session's, with
        // - STRICT_ALL_TABLES, so that the server refuses a value that doesn't fit instead of changing it (spec, decision 16);
        // - NO_AUTO_VALUE_ON_ZERO, so that a 0 typed into an auto-increment column is saved as 0, not as the next number;
        // - without NO_BACKSLASH_ESCAPES: with the settings the app uses, the driver writes every parameter into the statement with
        //   backslash escapes, also when the session has that mode, and the server would then keep the backslashes (measured with
        //   MySqlConnector 3.0.0).
        // - without MariaDB's EMPTY_STRING_IS_NULL: '' would be saved as NULL, and never be equal to a loaded ''.
        // The words are the server's own, from @@SESSION.sql_mode.
        internal static string ApplySqlMode(string sessionMode)
        {
            var words = sessionMode.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Where(word => !word.Equals("NO_BACKSLASH_ESCAPES", StringComparison.OrdinalIgnoreCase)
                    && !word.Equals(EmptyIsNull, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var word in new[] { "STRICT_ALL_TABLES", "NO_AUTO_VALUE_ON_ZERO" })
            {
                if (!words.Contains(word, StringComparer.OrdinalIgnoreCase))
                {
                    words.Add(word);
                }
            }
            return string.Join(",", words);
        }

        // ---- The review script ----

        internal const string RowChanged = "The row was changed or deleted since it was loaded";
        internal const string RowNotTaken = "The server didn't report the new row as one row";

        // Does what Apply does, as far as a MySQL script can: the same statements in one transaction, in the same session settings, the
        // time zone switched in the same places. Unlike Apply's session, this one goes on: the zone is put back at the end. It is
        // kept in a user variable until then, and only taken when the variable is empty: run again in one session after it stopped
        // in a statement in UTC, the script still knows the session's own zone.
        // An error stops the script in the app's Run (and in the mysql client), and the open transaction is then rolled back. What
        // it can't do is stop when a statement changes no row: plain MySQL has no IF outside a stored program. The comment says so.
        internal static string Script(MySqlEditTable table, IReadOnlyList<TableChange> changes)
        {
            var script = new StringBuilder();
            script.Append(CultureInfo.InvariantCulture, $"-- {changes.Count} change(s) to {InComment(table.Quoted)}. Apply runs them in one transaction.\n");
            script.Append("-- Apply also undoes everything when an UPDATE or a DELETE finds no row, because the row was changed or deleted since it was loaded.\n");
            script.Append("-- A MySQL script can't check a statement's row count, so this one doesn't: it commits all the same.\n");
            var statements = Statements(table, changes, literals: true);
            var inUtcZone = $"SET SESSION time_zone = '{Utc}';\n";
            var inSessionZone = $"SET SESSION time_zone = {ZoneVariable};\n";
            if (statements.Any(statement => statement.InUtc))
            {
                script.Append("-- The tab shows timestamp values in UTC, so a statement with one runs in UTC, the others in the session's own time zone.\n")
                    .Append("-- In a statement in UTC, NOW() and CURRENT_TIMESTAMP (a datetime default, ON UPDATE, a trigger) give UTC too,\n")
                    .Append("-- and so does a timestamp that a trigger or a stored generated column turns into a datetime.\n")
                    .Append(CultureInfo.InvariantCulture, $"SET {ZoneVariable} = COALESCE({ZoneVariable}, @@SESSION.time_zone);\n");
            }
            script.Append(ScriptModes("Apply", table.SqlMode, GivesAutoIncrementZero(table, changes)));
            script.Append("START TRANSACTION;\n");

            // A blank line between the groups (deletes, updates, inserts).
            var inUtc = false;
            foreach (var group in statements.GroupBy(statement => statement.Kind))
            {
                script.Append('\n');
                foreach (var statement in group)
                {
                    if (statement.InUtc != inUtc)
                    {
                        script.Append(statement.InUtc ? inUtcZone : inSessionZone);
                        inUtc = statement.InUtc;
                    }
                    script.Append(statement.Sql).Append('\n');
                }
            }
            if (inUtc)
            {
                script.Append(inSessionZone);
            }
            if (statements.Any(statement => statement.InUtc))
            {
                script.Append(CultureInfo.InvariantCulture, $"SET {ZoneVariable} = NULL;\n");
            }

            script.Append("\nCOMMIT;");
            return script.ToString();
        }

        // What a script has to add to the session's mode, or take from it, to do as the app does (ApplySqlMode). what: "Apply" or
        // "the import", for the comments. NO_BACKSLASH_ESCAPES doesn't matter to a script (MySqlSqlLiteral).
        internal static string ScriptModes(string what, string sessionMode, bool givesAutoIncrementZero)
        {
            var script = new StringBuilder();
            var modes = new List<string>();
            var session = sessionMode.Split(',');
            if (!session.Any(word => word is "STRICT_ALL_TABLES" or "STRICT_TRANS_TABLES"))
            {
                modes.Add("STRICT_ALL_TABLES");
            }
            if (!session.Contains("NO_AUTO_VALUE_ON_ZERO") && givesAutoIncrementZero)
            {
                modes.Add("NO_AUTO_VALUE_ON_ZERO");
            }
            if (modes.Count > 0)
            {
                script.Append("-- As in ").Append(what).Append(modes.Contains("STRICT_ALL_TABLES") ? ": a value that doesn't fit a column is refused, not changed" : "")
                    .Append(modes.Contains("NO_AUTO_VALUE_ON_ZERO") ? (modes.Count > 1 ? "; " : ": ") + "a 0 in an auto-increment column stays 0" : "")
                    .Append(".\n")
                    .Append("SET SESSION sql_mode = CONCAT(@@SESSION.sql_mode, '").Append(string.Concat(modes.Select(mode => "," + mode))).Append("');\n");
            }
            if (session.Contains(EmptyIsNull))
            {
                // SPACE(0): in this very mode '' would be NULL, the whole REPLACE too, and the session would lose all its modes.
                script.Append("-- As in ").Append(what).Append(": '' is an empty text, not NULL.\nSET SESSION sql_mode = REPLACE(@@SESSION.sql_mode, '" + EmptyIsNull + "', SPACE(0));\n");
            }
            return script.ToString();
        }

        private static bool GivesAutoIncrementZero(MySqlEditTable table, IReadOnlyList<TableChange> changes)
            => changes.Any(change => change.Kind == TableChangeKind.Insert
                && change.Cells.Any(cell => table.ByName[cell.Column] is { IsAutoIncrement: true } column && cell.Value is not null
                    && MySqlEditValue.Read(column, cell.Value).Text == "0"));
    }
}

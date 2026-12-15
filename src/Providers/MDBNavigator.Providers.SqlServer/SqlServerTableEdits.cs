using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Globalization;
using System.Text;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    // The table being edited, from its catalog rows.
    internal sealed class SqlServerEditTable
    {
        internal SqlServerEditTable(string schema, string name, IReadOnlyCollection<SqlServerEditColumnRow> rows)
        {
            Schema = schema;
            Name = name;
            Columns = rows.Where(row => row.Name is not null).Select(row => new SqlServerEditColumn(row)).ToList();
            // Exact names: they are the catalog's, and a case-sensitive database can have both Name and name.
            ByName = Columns.ToDictionary(column => column.Name, StringComparer.Ordinal);
            KeyColumns = Columns.Where(column => column.Column.KeyPosition is not null).OrderBy(column => column.Column.KeyPosition).ToList();
            IsMemoryOptimized = rows.Any(row => row.IsMemoryOptimized);
            HasTriggers = rows.Any(row => row.Triggers > 0);
            HasInsteadOfTriggers = rows.Any(row => row.InsteadOfTriggers > 0);
            ReadOnlyReason = Columns.Count == 0 ? "This table has no columns besides those SQL Server adds, so there is nothing to show or change here."
                : KeyColumns.FirstOrDefault(column => column.KeyProblem is not null) is { } key
                    ? $"The primary key column \"{key.Name}\" {key.KeyProblem}, so a row can't be told from the others and can't be changed here."
                : null;
        }

        internal string Schema { get; }
        internal string Name { get; }
        internal IReadOnlyList<SqlServerEditColumn> Columns { get; }
        internal IReadOnlyDictionary<string, SqlServerEditColumn> ByName { get; }
        // In key order.
        internal IReadOnlyList<SqlServerEditColumn> KeyColumns { get; }
        internal bool IsMemoryOptimized { get; }
        internal bool HasTriggers { get; }
        internal bool HasInsteadOfTriggers { get; }
        // Why the rows can't be changed although the table has a primary key; null when they can, or when it has none.
        internal string? ReadOnlyReason { get; }
        internal bool IsEditable => KeyColumns.Count > 0 && ReadOnlyReason is null;

        // A row's key that another key could look like: half of a character outside the BMP (its JSON is U+FFFD), or U+FFFD
        // itself, which SQL Server also shows for bytes that are no character. See SqlServerTableEdits.IsKeyUnclear too.
        internal bool HasUnclearKey(IReadOnlyList<string?> values)
            => Enumerable.Range(0, Columns.Count).Any(i => Columns[i].Column.KeyPosition is not null && SqlServerEditValue.IsUnclear(values[i]));

        internal string QualifiedName => Qualified(Schema, Name);
        // A memory-optimized table is read in a transaction only with this isolation level.
        internal string Hint => IsMemoryOptimized ? " WITH (SNAPSHOT)" : "";
    }

    // A new value for a char, varchar or text column that the server must check (SqlServerEditValue.NeedsCodePageCheck).
    internal sealed record SqlServerCodePageValue(int ChangeIndex, SqlServerEditColumn Column, string Value);

    internal sealed record SqlServerEditStatement(int ChangeIndex, TableChangeKind Kind, string Sql, IReadOnlyList<SqlParameter> Parameters);

    // Turns a list of changes into statements: with parameters (what Apply runs) or with literals (the review script). Both
    // come from the same code and differ only in how a value is written. Pure, so it has unit tests.
    internal static class SqlServerTableEdits
    {
        // ---- Validation: PostgresTableEditor's rules and words, and those for the values ----

        // Throws InvalidScriptException for a change that can't be made as asked. Returns the values only the server can check.
        internal static IReadOnlyList<SqlServerCodePageValue> Validate(SqlServerEditTable table, IReadOnlyList<TableChange> changes)
        {
            if (!table.IsEditable)
            {
                throw new InvalidScriptException(table.ReadOnlyReason ?? "The table has no primary key, so its rows can't be changed here.");
            }

            var toCheck = new List<SqlServerCodePageValue>();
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
                        if (SqlServerEditValue.IsUnclear(change.Key[k]))
                        {
                            throw new InvalidScriptException(prefix + $"the key value of \"{table.KeyColumns[k].Name}\" has a character that stands for an unknown one, so the row can't be told from others.");
                        }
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
                    if (cell.Value is not null)
                    {
                        if (SqlServerEditValue.Read(column, cell.Value).Problem is { } problem)
                        {
                            throw NotAsTyped(i, column, problem);
                        }
                        if (SqlServerEditValue.NeedsCodePageCheck(column, cell.Value))
                        {
                            toCheck.Add(new SqlServerCodePageValue(i, column, cell.Value));
                        }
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
                if (change.Kind == TableChangeKind.Delete && change.Cells.Count > 0)
                {
                    throw new InvalidScriptException(prefix + "a delete has no column values.");
                }
            }

            RefuseTakenKeys(table, changes);
            return toCheck;
        }

        private static string Prefix(int changeIndex) => string.Create(CultureInfo.InvariantCulture, $"Change {changeIndex + 1}: ");

        internal static InvalidScriptException NotAsTyped(int changeIndex, SqlServerEditColumn column, string problem)
            => new(Prefix(changeIndex) + $"the value for \"{column.Name}\" can't be saved as it was typed: {problem}.");

        private static string ReasonInWords(ColumnReadOnlyReason reason) => reason switch
        {
            ColumnReadOnlyReason.Generated => "the database computes it",
            ColumnReadOnlyReason.Identity => "it is an identity column",
            ColumnReadOnlyReason.Hidden => "its value is hidden from this login",
            ColumnReadOnlyReason.Unsupported => "values of its type are not edited here",
            _ => "it is binary data"
        };

        // A value as it was loaded, in our own text form. A text is compared as it is, whatever its length.
        private static string Loaded(int changeIndex, SqlServerEditColumn column, string value)
        {
            if (column.Kind is SqlServerEditKind.UnicodeText or SqlServerEditKind.AnsiText or SqlServerEditKind.Xml)
            {
                return value;
            }
            return SqlServerEditValue.Read(column, value).Text
                ?? throw new InvalidScriptException(Prefix(changeIndex) + $"the loaded value of \"{column.Name}\" isn't one this column can have.");
        }

        // An update that gives its row the key another updated row was loaded with. While both rows are there, the primary
        // key refuses it. But when someone else has deleted the other row, it goes through, and the other update would then
        // find this row under its key. So it is refused; one after the other they work.
        private static void RefuseTakenKeys(SqlServerEditTable table, IReadOnlyList<TableChange> changes)
        {
            var loadedKeys = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < changes.Count; i++)
            {
                if (changes[i].Kind == TableChangeKind.Update)
                {
                    loadedKeys.TryAdd(KeyText(table.KeyColumns.Select((column, k) => Loaded(i, column, changes[i].Key![k]))), i);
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
                    change.Cells.FirstOrDefault(cell => cell.Column == column.Name) is { Value: { } value }
                        ? SqlServerEditValue.Read(column, value).Text! : Loaded(i, column, change.Key![k])));
                if (loadedKeys.TryGetValue(newKey, out var other) && other != i)
                {
                    throw new InvalidScriptException(Prefix(i) + string.Create(CultureInfo.InvariantCulture,
                        $"it gives the row the key of the row in change {other + 1}. Apply one of the two first, then the other."));
                }
            }
        }

        // The values' lengths keep ("ab", "c") and ("a", "bc") apart.
        private static string KeyText(IEnumerable<string> values)
            => string.Concat(values.Select(value => string.Create(CultureInfo.InvariantCulture, $"{value.Length}:{value}")));

        // For the SELECT of the rows: 1 for a row with a char or varchar key whose bytes aren't the ones SQL Server makes of
        // its text. Some code pages have two codes for one character (Japanese: 0x81E0 and 0x8790), or bytes that are none.
        // An update or a delete by that text would find the row with the usual code instead.
        internal static string IsKeyUnclear(SqlServerEditTable table)
        {
            var checks = table.KeyColumns.Where(column => column.Kind == SqlServerEditKind.AnsiText).Select(column =>
            {
                var again = $"CONVERT(varchar(8000), {SqlServerEditValue.Collated(column, $"CONVERT(nvarchar(4000), {column.Quoted})")})";
                return $"(CONVERT(varbinary(8000), {column.Quoted}) = CONVERT(varbinary(8000), {again}) AND DATALENGTH({column.Quoted}) = DATALENGTH({again}))";
            }).ToList();
            return checks.Count == 0 ? "0" : $"CASE WHEN {string.Join(" AND ", checks)} THEN 0 ELSE 1 END";
        }

        // ---- Statements ----

        // Deletes, then updates, then inserts, each in the order the changes were given, so that deleting a row and adding
        // one with the same key works. Only after Validate.
        internal static IReadOnlyList<SqlServerEditStatement> Statements(SqlServerEditTable table, IReadOnlyList<TableChange> changes, bool literals)
        {
            var statements = new List<SqlServerEditStatement>();
            foreach (var kind in new[] { TableChangeKind.Delete, TableChangeKind.Update, TableChangeKind.Insert })
            {
                for (var i = 0; i < changes.Count; i++)
                {
                    if (changes[i].Kind == kind)
                    {
                        var values = new Values(literals);
                        statements.Add(new SqlServerEditStatement(i, kind, Statement(table, changes[i], i, values), values.Parameters));
                    }
                }
            }
            return statements;
        }

        private static string Statement(SqlServerEditTable table, TableChange change, int index, Values values)
        {
            string Assigned(CellChange cell)
            {
                var column = table.ByName[cell.Column];
                return cell.Value is null ? "NULL" : SqlServerEditValue.Assigned(column, values.Add(SqlServerEditValue.Read(column, cell.Value).Text!));
            }

            string Key() => string.Join(" AND ", table.KeyColumns.Select((column, k) =>
            {
                var loaded = Loaded(index, column, change.Key![k]);
                return SqlServerEditValue.KeyCondition(column, values.Add(loaded), loaded.Length);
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
                return SqlServerEditValue.Unchanged(column, values.Add(loaded), loaded.Length);
            }

            switch (change.Kind)
            {
                case TableChangeKind.Delete:
                    return $"DELETE FROM {table.QualifiedName}{table.Hint}\nWHERE {Key()};";
                case TableChangeKind.Update:
                    var set = string.Join(", ", change.Cells.Select(cell => $"{Quote(cell.Column)} = {Assigned(cell)}"));
                    return $"UPDATE {table.QualifiedName}{table.Hint} SET {set}\nWHERE {Key()}\n  AND {string.Join("\n  AND ", change.Cells.Select(Unchanged))};";
                default:
                    return change.Cells.Count == 0
                        ? $"INSERT INTO {table.QualifiedName}{table.Hint} DEFAULT VALUES;"
                        : $"INSERT INTO {table.QualifiedName}{table.Hint} ({string.Join(", ", change.Cells.Select(cell => Quote(cell.Column)))})\n"
                            + $"VALUES ({string.Join(", ", change.Cells.Select(Assigned))});";
            }
        }

        // The values of one statement: literals (the script) or parameters. A parameter has the type its literal would
        // have, so the server converts both in the same way.
        private sealed class Values
        {
            private const int MaxSizedLength = 4000;
            private readonly bool _literals;
            private readonly List<SqlParameter> _parameters = [];

            internal Values(bool literals) => _literals = literals;

            internal IReadOnlyList<SqlParameter> Parameters => _parameters;

            internal string Add(string value)
            {
                if (_literals)
                {
                    return SqlServerSqlLiteral.For(value);
                }
                var name = string.Create(CultureInfo.InvariantCulture, $"@p{_parameters.Count}");
                _parameters.Add(new SqlParameter(name, SqlDbType.NVarChar, value.Length > MaxSizedLength ? -1 : MaxSizedLength) { Value = value });
                return name;
            }
        }

        // ---- The review script ----

        internal const string RowChanged = "The row was changed or deleted since it was loaded";
        internal const string RowNotTaken = "The table did not take the new row: an index ignores duplicates, or a trigger left it out";

        // Does by hand what Apply does: the same statements in one transaction, each must touch exactly one row, and any
        // error undoes everything. TRY and CATCH because a trigger's RAISERROR alone doesn't stop a script. What Apply has
        // besides is the guard against triggers that end the transaction (SqlServerGuardedTransaction); it would hide the
        // statements, so the script only says so.
        internal static string Script(SqlServerEditTable table, IReadOnlyList<TableChange> changes)
        {
            var script = new StringBuilder();
            script.Append(CultureInfo.InvariantCulture, $"-- {changes.Count} change(s) to {InComment(table.QualifiedName)}. Apply runs them in one transaction.\n");
            if (table.HasInsteadOfTriggers)
            {
                script.Append("-- The table has a trigger that runs instead of a statement and decides what is saved.\n");
            }
            if (table.HasTriggers)
            {
                script.Append("-- If a trigger of the table ends the transaction (COMMIT, ROLLBACK), this script can save a part of the changes, or none, without an error. Apply guards against that.\n");
            }
            script.Append("SET XACT_ABORT ON;\nBEGIN TRY\nBEGIN TRANSACTION;\n");

            // A blank line between the groups (deletes, updates, inserts).
            foreach (var group in Statements(table, changes, literals: true).GroupBy(statement => statement.Kind))
            {
                script.Append('\n');
                foreach (var statement in group)
                {
                    script.Append(statement.Sql).Append(CultureInfo.InvariantCulture,
                        $"\nIF @@ROWCOUNT <> 1 THROW 50000, N'{Prefix(statement.ChangeIndex)}{(statement.Kind == TableChangeKind.Insert ? RowNotTaken : RowChanged)}.', 1;\n");
                }
            }

            script.Append("\nCOMMIT TRANSACTION;\nEND TRY\nBEGIN CATCH\nIF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;\nTHROW;\nEND CATCH;");
            return script.ToString();
        }
    }
}

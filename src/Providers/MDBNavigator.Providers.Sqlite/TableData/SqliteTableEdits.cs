using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // Parameters: the values of ?1, ?2 and so on, in this order. Empty for the review script.
    internal sealed record SqliteEditStatement(int ChangeIndex, TableChangeKind Kind, string Sql, IReadOnlyList<SqliteValue> Parameters);

    // Turns a list of changes into statements: with parameters (what Apply runs) or with literals (the review script). Both come from the same
    // code and differ only in how a value is written. Pure, so it has unit tests.
    internal static class SqliteTableEdits
    {
        // ---- Validation: MySqlTableEdits' rules and words, and those for the values ----

        // Throws InvalidScriptException for a change that can't be made as asked.
        internal static void Validate(SqliteEditTable table, IReadOnlyList<TableChange> changes)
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
                    // Rows with a NULL in the key aren't offered for a change (SqliteTableEditor), so a missing one is a mistake in the request.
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
                    if (column.IsGenerated)
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" can't be changed (the database computes it).");
                    }
                    if (!seen.Add(cell.Column))
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" appears twice.");
                    }
                    // SQLite takes a NULL in most primary keys, for any number of rows, and none of them could be changed here again. In an
                    // INTEGER PRIMARY KEY it means "the next number": the column is left out of the insert for that.
                    if (cell.Value is null && (column.KeyPosition is not null || !column.IsNullable))
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" doesn't allow NULL{(column.KeyPosition is not null ? " here: it is part of the primary key" : "")}.");
                    }
                    if (cell.Value is not null && SqliteEditValue.Read(column, cell.Value).Problem is { } problem)
                    {
                        throw new InvalidScriptException(prefix + $"the value for \"{column.Name}\" can't be saved as it was typed: {problem}.");
                    }
                    if (change.Kind == TableChangeKind.Update && cell.Original is not null)
                    {
                        _ = Loaded(i, column, cell.Original);
                    }
                }

                if (change.Kind == TableChangeKind.Insert
                    && table.KeyColumns.FirstOrDefault(column => !column.IsRowNumber && !column.HasDefault && !column.IsGenerated && !seen.Contains(column.Name)) is { } missing)
                {
                    throw new InvalidScriptException(prefix + $"the column \"{missing.Name}\" needs a value: it is part of the primary key, and SQLite would save the row with NULL in it.");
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
        }

        private static string Prefix(int changeIndex) => string.Create(CultureInfo.InvariantCulture, $"Change {changeIndex + 1}: ");

        // A value as it was loaded.
        private static SqliteValue Loaded(int changeIndex, SqliteEditColumn column, string value)
            => SqliteEditValue.Read(column, value).Value
                ?? throw new InvalidScriptException(Prefix(changeIndex) + $"the loaded value of \"{column.Name}\" isn't one this column can have.");

        // Only after Validate has read it once.
        private static SqliteValue Typed(SqliteEditColumn column, string value) => SqliteEditValue.Read(column, value).Value!;

        // As MySqlTableEdits.RefuseTakenKeys: an update that gives its row the key another updated row was loaded with. When someone else has
        // deleted the other row it would go through, and the other update would then find this row under its key.
        private static void RefuseTakenKeys(SqliteEditTable table, IReadOnlyList<TableChange> changes)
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
                if (change.Kind != TableChangeKind.Update || !change.Cells.Any(cell => table.ByName[cell.Column].KeyPosition is not null))
                {
                    continue;
                }
                var newKey = KeyText(table.KeyColumns.Select((column, k) =>
                    change.Cells.FirstOrDefault(cell => cell.Column == column.Name) is { Value: { } value } ? Typed(column, value) : Loaded(i, column, change.Key![k])));
                if (loadedKeys.TryGetValue(newKey, out var other) && other != i)
                {
                    throw new InvalidScriptException(Prefix(i) + string.Create(CultureInfo.InvariantCulture,
                        $"it gives the row the key of the row in change {other + 1}. Apply one of the two first, then the other."));
                }
            }
        }

        // A comma can't be part of what comes before it: every literal says where it ends.
        private static string KeyText(IEnumerable<SqliteValue> values) => string.Join(", ", values.Select(value => value.Literal));

        // ---- Statements ----

        // Deletes, then updates, then inserts, each in the order the changes were given, so that deleting a row and adding one
        // with the same key works. Only after Validate.
        internal static IReadOnlyList<SqliteEditStatement> Statements(SqliteEditTable table, IReadOnlyList<TableChange> changes, bool literals)
        {
            var statements = new List<SqliteEditStatement>();
            foreach (var kind in new[] { TableChangeKind.Delete, TableChangeKind.Update, TableChangeKind.Insert })
            {
                for (var i = 0; i < changes.Count; i++)
                {
                    if (changes[i].Kind == kind)
                    {
                        var values = new Values(literals);
                        statements.Add(new SqliteEditStatement(i, kind, Statement(table, changes[i], i, values), values.Parameters));
                    }
                }
            }
            return statements;
        }

        private static string Statement(SqliteEditTable table, TableChange change, int index, Values values)
        {
            string Assigned(CellChange cell) => cell.Value is null ? "NULL" : values.Add(Typed(table.ByName[cell.Column], cell.Value));

            string Key() => string.Join(" AND ", table.KeyColumns.Select((column, k) => Equal(column, Loaded(index, column, change.Key![k]), values, key: true)));

            // Each changed cell still has the value it was loaded with, so a cell someone else changed is not overwritten.
            string Unchanged(CellChange cell)
            {
                var column = table.ByName[cell.Column];
                return cell.Original is null ? $"{column.Quoted} IS NULL" : Equal(column, Loaded(index, column, cell.Original), values, key: false);
            }

            // A table can say that a row with a taken key replaces the other one, or is left out, without an error (ON CONFLICT REPLACE, IGNORE).
            // Here it is an error, as in every other table. Only for such a table: the word also changes what the statements of a trigger do.
            var orAbort = table.HasConflictRule ? "OR ABORT " : "";
            switch (change.Kind)
            {
                case TableChangeKind.Delete:
                    return $"DELETE FROM {table.Quoted}\nWHERE {Key()};";
                case TableChangeKind.Update:
                    var set = string.Join(", ", change.Cells.Select(cell => $"{SqliteIdentifier.Quote(cell.Column)} = {Assigned(cell)}"));
                    return $"UPDATE {orAbort}{table.Quoted} SET {set}\nWHERE {Key()}\n  AND {string.Join("\n  AND ", change.Cells.Select(Unchanged))};";
                default:
                    return change.Cells.Count == 0
                        ? $"INSERT {orAbort}INTO {table.Quoted} DEFAULT VALUES;"
                        : $"INSERT {orAbort}INTO {table.Quoted} ({string.Join(", ", change.Cells.Select(cell => SqliteIdentifier.Quote(cell.Column)))})\n"
                            + $"VALUES ({string.Join(", ", change.Cells.Select(Assigned))});";
            }
        }

        // Exactly this value. 5 = 5.0 in SQLite, and only a column without a type can hold both; texts, numbers and blobs are never equal to each
        // other. A column that compares texts in another way (NOCASE) finds more than one; its index only helps the plain comparison.
        private static string Equal(SqliteEditColumn column, SqliteValue value, Values values, bool key)
        {
            var name = column.Quoted;
            var literal = values.Add(value);
            return value.Kind switch
            {
                SqliteValueKind.Integer when column.Affinity == SqliteAffinity.None => $"{name} = {literal} AND typeof({name}) = 'integer'",
                SqliteValueKind.Real when column.Affinity == SqliteAffinity.None => $"{name} = {literal} AND typeof({name}) = 'real'",
                SqliteValueKind.Text or SqliteValueKind.InvalidText when !column.IsBinary
                    => (key ? $"{name} = {literal} AND " : "") + $"{name} = {literal} COLLATE BINARY",
                _ => $"{name} = {literal}"
            };
        }

        // The values of one statement: as literals (the script) or as parameters.
        private sealed class Values(bool literals)
        {
            private readonly List<SqliteValue> _parameters = [];

            internal IReadOnlyList<SqliteValue> Parameters => _parameters;

            internal string Add(SqliteValue value)
            {
                if (literals)
                {
                    return value.Literal;
                }
                _parameters.Add(value);
                return string.Create(CultureInfo.InvariantCulture, $"?{_parameters.Count}");
            }
        }

        // ---- The review script ----

        internal const string Begin = "BEGIN IMMEDIATE";

        // Does what Apply does, as far as a SQLite script can: the same statements in one transaction. An error stops the script in the app's Run,
        // and the open transaction is then undone. What it can't do is stop when a statement changes no row. The comments say so.
        internal static string Script(SqliteEditTable table, IReadOnlyList<TableChange> changes)
        {
            var script = new StringBuilder();
            script.Append(CultureInfo.InvariantCulture, $"-- {changes.Count} change(s) to {SqliteIdentifier.InComment(table.Quoted)}. Apply runs them in one transaction.\n");
            script.Append("-- Apply also undoes everything when an UPDATE or a DELETE finds no row, because the row was changed or deleted since it was loaded.\n");
            script.Append("-- A SQLite script can't check a statement's row count, so this one doesn't: it commits all the same.\n");
            script.Append("-- For the sqlite3 program: type .bail on first, or it goes on after an error, and PRAGMA foreign_keys = ON; or it doesn't check them.\n");
            script.Append(Begin).Append(";\n");
            // A blank line between the groups (deletes, updates, inserts).
            foreach (var group in Statements(table, changes, literals: true).GroupBy(statement => statement.Kind))
            {
                script.Append('\n');
                foreach (var statement in group)
                {
                    script.Append(statement.Sql).Append('\n');
                }
            }
            return script.Append("\nCOMMIT;").ToString();
        }
    }
}

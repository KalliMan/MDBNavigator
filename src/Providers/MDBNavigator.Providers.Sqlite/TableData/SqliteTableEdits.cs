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
        // ---- Validation: TableChangeRules' rules and words, the same for every database type, and those for the values ----

        // Throws InvalidScriptException for a change that can't be made as asked.
        internal static void Validate(SqliteEditTable table, IReadOnlyList<TableChange> changes)
        {
            TableChangeRules.CheckTable(table.KeyColumns.Count, table.ReadOnlyReason);

            for (var i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                var prefix = TableChangeRules.Prefix(i);

                // Rows with a NULL in the key aren't offered for a change (SqliteTableEditor), so a key value is never missing here either.
                TableChangeRules.CheckKey(i, change, table.KeyColumns.Count);
                // An insert has none.
                if (change.Key is not null)
                {
                    for (var k = 0; k < change.Key.Count; k++)
                    {
                        _ = Loaded(i, table.KeyColumns[k], change.Key[k]);
                    }
                }

                var named = new HashSet<string>(StringComparer.Ordinal);
                foreach (var cell in change.Cells)
                {
                    var column = TableChangeRules.CheckColumn(i, cell, table.ByName, WhyReadOnly, named);
                    // SQLite takes a NULL in most primary keys, for any number of rows, and none of them could be changed here again. In an
                    // INTEGER PRIMARY KEY it means "the next number": the column is left out of the insert for that.
                    if (cell.Value is null && (column.KeyPosition is not null || !column.IsNullable))
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" doesn't allow NULL{(column.KeyPosition is not null ? " here: it is part of the primary key" : "")}.");
                    }
                    if (cell.Value is not null && SqliteEditValue.Read(column, cell.Value).Problem is { } problem)
                    {
                        throw TableChangeRules.NotAsTyped(i, column.Name, problem);
                    }
                    if (change.Kind == TableChangeKind.Update && cell.Original is not null)
                    {
                        _ = Loaded(i, column, cell.Original);
                    }
                }

                if (change.Kind == TableChangeKind.Insert
                    && table.KeyColumns.FirstOrDefault(column => !column.IsRowNumber && !column.HasDefault && !column.IsGenerated && !named.Contains(column.Name)) is { } missing)
                {
                    throw new InvalidScriptException(prefix + $"the column \"{missing.Name}\" needs a value: it is part of the primary key, and SQLite would save the row with NULL in it.");
                }
                TableChangeRules.CheckCellCount(i, change);
            }

            // Keys are compared as their literals, which say what kind of value each is: 5, 5.0 and '5' are three keys.
            TableChangeRules.RefuseTakenKeys(changes, table.KeyColumns, column => column.Name,
                loaded: (i, column, value) => Loaded(i, column, value).Literal,
                typed: (column, value) => Typed(column, value).Literal);
        }

        // Only a generated column can't be changed here.
        private static string? WhyReadOnly(SqliteEditColumn column) => column.IsGenerated ? "the database computes it" : null;

        // A value as it was loaded.
        private static SqliteValue Loaded(int changeIndex, SqliteEditColumn column, string value)
            => SqliteEditValue.Read(column, value).Value ?? throw TableChangeRules.NotLoaded(changeIndex, column.Name);

        // Only after Validate has read it once.
        private static SqliteValue Typed(SqliteEditColumn column, string value) => SqliteEditValue.Read(column, value).Value!;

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

using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using Oracle.ManagedDataAccess.Client;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // JsonColumns: for a lock, the columns whose JSON is looked at, in the order of the query's columns after the first.
    internal sealed record OracleEditStatement(int ChangeIndex, TableChangeKind Kind, string Sql, IReadOnlyList<OracleParameter> Parameters, IReadOnlyList<string> JsonColumns);

    // Turns a list of changes into statements: with parameters (what Apply runs) or with literals (the review script). Both come from the same code and differ
    // only in how a text is written. Pure, so it has unit tests.
    internal static class OracleTableEdits
    {
        // To Oracle an empty text is NULL (spec, decision 15). The UI shows it so before Apply (emptyTextIsNull in sqlDialect.ts); a request of another client gets the
        // same. An empty CLOB is not NULL, so a loaded value stays as it is.
        internal static IReadOnlyList<TableChange> EmptyAsNull(IReadOnlyList<TableChange> changes)
            => changes.Select(change => new TableChange
            {
                Kind = change.Kind,
                Key = change.Key,
                Cells = change.Cells.Select(cell => cell.Value is "" ? new CellChange { Column = cell.Column, Value = null, Original = cell.Original } : cell).ToList()
            }).ToList();

        // ---- Validation: TableChangeRules' rules and words, the same for every database type, and those for the values ----

        // Throws InvalidScriptException for a change that can't be made as asked. changes: from EmptyAsNull.
        internal static void Validate(OracleEditTable table, IReadOnlyList<TableChange> changes)
        {
            TableChangeRules.CheckTable(table.KeyColumns.Count, table.ReadOnlyReason);

            for (var i = 0; i < changes.Count; i++)
            {
                var change = changes[i];

                TableChangeRules.CheckKey(i, change, table.KeyColumns.Count);
                // An insert has none.
                if (change.Key is not null)
                {
                    for (var k = 0; k < change.Key.Count; k++)
                    {
                        // No key value is NULL.
                        _ = change.Key[k].Length == 0 ? throw TableChangeRules.NotLoaded(i, table.KeyColumns[k].Name) : Loaded(i, table.KeyColumns[k], change.Key[k]);
                    }
                }

                var named = new HashSet<string>(StringComparer.Ordinal);
                foreach (var cell in change.Cells)
                {
                    var column = TableChangeRules.CheckColumn(i, cell, table.ByName, WhyReadOnly, named);
                    if (cell.Value is null && !column.Column.IsNullable)
                    {
                        throw new InvalidScriptException(TableChangeRules.Prefix(i) + $"the column \"{cell.Column}\" doesn't allow NULL"
                            + (column.Kind is OracleEditKind.Text or OracleEditKind.LargeText ? ", and to Oracle an empty text is NULL." : "."));
                    }
                    if (cell.Value is not null && OracleEditValue.Read(column, cell.Value).Problem is { } problem)
                    {
                        throw TableChangeRules.NotAsTyped(i, column.Name, problem);
                    }
                    if (change.Kind == TableChangeKind.Update && cell.Original is not null)
                    {
                        _ = Loaded(i, column, cell.Original);
                    }
                }

                TableChangeRules.CheckCellCount(i, change);
            }

            TableChangeRules.RefuseTakenKeys(changes, table.KeyColumns, column => column.Name,
                loaded: (i, column, value) => KeyForm(column, Loaded(i, column, value)),
                typed: (column, value) => KeyForm(column, OracleEditValue.Read(column, value).Text!));
        }

        private static string? WhyReadOnly(OracleEditColumn column) => column.Column.ReadOnly switch
        {
            null => null,
            ColumnReadOnlyReason.Generated => "the database computes it",
            ColumnReadOnlyReason.Identity => "the database numbers it",
            ColumnReadOnlyReason.Binary => "it is binary data",
            _ => "values of its type are not edited here"
        };

        private static string Loaded(int changeIndex, OracleEditColumn column, string value)
            => (value.Length == 0 && column.Kind != OracleEditKind.LargeText ? null : OracleEditValue.Read(column, value, isLoaded: true).Text)
                ?? throw TableChangeRules.NotLoaded(changeIndex, column.Name);

        // A CHAR is filled up with blanks, so ab and ab_ are one key.
        private static string KeyForm(OracleEditColumn column, string text) => column.IsFixedLength ? text.TrimEnd(' ') : text;

        // ---- Statements ----

        // Deletes, then updates, then inserts, each in the order the changes were given, so that deleting a row and adding one with the same key
        // works. Only after Validate. Without a ; at the end, which Oracle before 23 refuses.
        internal static IReadOnlyList<OracleEditStatement> Statements(OracleEditTable table, IReadOnlyList<TableChange> changes, bool literals)
            => InOrder(changes).Select(i =>
            {
                var values = new Values(table, literals);
                return new OracleEditStatement(i, changes[i].Kind, Statement(table, changes[i], i, values), values.Parameters, []);
            }).ToList();

        // Apply takes the lock of every row that it changes or deletes before it changes anything: with a time limit, which an UPDATE can't have, and with the same
        // conditions, so a row that somebody has changed is found here too.
        internal static IReadOnlyList<OracleEditStatement> Locks(OracleEditTable table, IReadOnlyList<TableChange> changes, int waitSeconds)
            => InOrder(changes).Where(i => changes[i].Kind != TableChangeKind.Insert).Select(i =>
            {
                var change = changes[i];
                var values = new Values(table, literals: false);
                var json = OverwrittenJson(table, change).ToList();
                var sql = string.Create(CultureInfo.InvariantCulture,
                    $"SELECT 1{string.Concat(json.Select(column => ", " + OracleEditValue.IsPlainJson(column)))}\nFROM {table.WithSchema}\nWHERE {Where(table, change, i, values)}\nFOR UPDATE WAIT {waitSeconds}");
                return new OracleEditStatement(i, change.Kind, sql, values.Parameters, json.Select(column => column.Name).ToList());
            }).ToList();

        // For a lock of the whole table that another session has: FOR UPDATE WAIT waits for that one without an end (tried). This is the lock that every change
        // of a row takes by itself.
        internal static string TableLock(OracleEditTable table, int waitSeconds)
            => string.Create(CultureInfo.InvariantCulture, $"LOCK TABLE {table.WithSchema} IN ROW EXCLUSIVE MODE WAIT {waitSeconds}");

        // How many of these loaded rows have another key than the one that was shown: with data redaction a SELECT shows made-up values, while a WHERE works with
        // the real ones, so a change would go to another row. The rows are named by their ROWID, and one that is gone by now doesn't count.
        internal static OracleEditStatement WrongKeys(OracleEditTable table, IReadOnlyList<(string RowId, IReadOnlyList<string> Key)> rows)
        {
            var values = new Values(table, literals: false);
            var ids = rows.Select(row => values.AddText(row.RowId)).ToList();
            var right = rows.Select((row, r) => $"ROWID = {ids[r]} AND " + string.Join(" AND ", table.KeyColumns.Select((column, k) =>
                OracleEditValue.Equal(column, Loaded(r, column, row.Key[k]), text => values.Add(column, text)))));
            return new OracleEditStatement(0, TableChangeKind.Update,
                $"SELECT COUNT(*)\nFROM {table.WithSchema}\nWHERE ROWID IN ({string.Join(", ", ids)})\n  AND NOT ({string.Join("\n  OR ", right)})", values.Parameters, []);
        }

        private static IEnumerable<int> InOrder(IReadOnlyList<TableChange> changes)
            => new[] { TableChangeKind.Delete, TableChangeKind.Update, TableChangeKind.Insert }
                .SelectMany(kind => Enumerable.Range(0, changes.Count).Where(i => changes[i].Kind == kind));

        private static string Statement(OracleEditTable table, TableChange change, int index, Values values)
        {
            string Assigned(CellChange cell)
            {
                var column = table.ByName[cell.Column];
                return cell.Value is null ? "NULL"
                    : OracleEditValue.Converted(column, values.Add(column, OracleEditValue.Sent(column, OracleEditValue.Read(column, cell.Value).Text!)));
            }

            // The script stays as its user would write it.
            var name = values.AreLiterals ? table.Written : table.WithSchema;
            switch (change.Kind)
            {
                case TableChangeKind.Delete:
                    return $"DELETE FROM {name}\nWHERE {Where(table, change, index, values)}";
                case TableChangeKind.Update:
                    var set = string.Join(", ", change.Cells.Select(cell => $"{table.ByName[cell.Column].Written} = {Assigned(cell)}"));
                    return $"UPDATE {name} SET {set}\nWHERE {Where(table, change, index, values)}";
                default:
                    // Oracle has no row of nothing but defaults, so one column says so.
                    return change.Cells.Count == 0
                        ? $"INSERT INTO {name} ({table.Columns.First(column => !column.IsVirtual).Written})\nVALUES (DEFAULT)"
                        : $"INSERT INTO {name} ({string.Join(", ", change.Cells.Select(cell => table.ByName[cell.Column].Written))})\n"
                            + $"VALUES ({string.Join(", ", change.Cells.Select(Assigned))})";
            }
        }

        // The row's key, and that each changed cell still has the value it was loaded with, so a cell someone else changed is not overwritten.
        private static string Where(OracleEditTable table, TableChange change, int index, Values values)
        {
            string Same(OracleEditColumn column, string? loaded) => loaded is null ? $"{column.Written} IS NULL"
                : OracleEditValue.Equal(column, Loaded(index, column, loaded), text => values.Add(column, text));

            var key = string.Join(" AND ", table.KeyColumns.Select((column, k) => Same(column, change.Key![k])));
            var conditions = change.Cells.Select(cell => Same(table.ByName[cell.Column], cell.Original)).Prepend(key);
            // A script has no lock that looks at the JSON first (Locks), so its UPDATE must not find a row whose JSON would lose its types.
            if (values.AreLiterals)
            {
                conditions = conditions.Concat(OverwrittenJson(table, change).Select(column => $"{OracleEditValue.IsPlainJson(column)} = 1"));
            }
            return string.Join("\n  AND ", conditions);
        }

        // The JSON columns that a change gives a new value. To NULL nothing is lost that the text didn't show.
        private static IEnumerable<OracleEditColumn> OverwrittenJson(OracleEditTable table, TableChange change)
            => change.Cells.Where(cell => cell.Value is not null).Select(cell => table.ByName[cell.Column]).Where(column => column.Kind == OracleEditKind.Json);

        // The texts of one statement: as literals (the script) or as parameters.
        private sealed class Values(OracleEditTable table, bool literals)
        {
            private readonly List<OracleParameter> _parameters = [];

            internal IReadOnlyList<OracleParameter> Parameters => _parameters;

            internal bool AreLiterals => literals;

            internal string Add(OracleEditColumn column, string text)
            {
                // TRUE and FALSE are words, and a number is written as one where it isn't a parameter.
                if (column.Kind == OracleEditKind.Boolean || (literals && column.Kind == OracleEditKind.Number))
                {
                    return text.ToUpperInvariant();
                }
                var isLarge = column.Kind is OracleEditKind.LargeText or OracleEditKind.Json;
                if (literals)
                {
                    return OracleSqlLiteral.For(text, column.IsNational, isLarge, table.IsUnicode);
                }
                // Each kind of text in the character set of its column: in another one, = would turn the column instead of the value, and not use its index.
                var type = (isLarge, column.IsNational) switch
                {
                    (true, true) => OracleDbType.NClob,
                    (true, false) => OracleDbType.Clob,
                    (false, true) => OracleDbType.NVarchar2,
                    _ => OracleDbType.Varchar2
                };
                return Add(type, text);
            }

            // A text that belongs to no column.
            internal string AddText(string text) => Add(OracleDbType.Varchar2, text);

            private string Add(OracleDbType type, string text)
            {
                var name = string.Create(CultureInfo.InvariantCulture, $"p{_parameters.Count}");
                _parameters.Add(new OracleParameter(name, type) { Value = text });
                return ":" + name;
            }
        }

        // ---- Characters that the server's own character set doesn't have ----

        // The characters of the new values that go through that set, each once; empty when it has every one. A column in the national set doesn't need it.
        internal static IReadOnlyList<Rune> DoubtfulCharacters(OracleEditTable table, IReadOnlyList<TableChange> changes)
            => table.IsUnicode ? []
                : ThroughServerSet(table, changes).SelectMany(cell => cell.Value.EnumerateRunes()).Where(rune => !rune.IsAscii).Distinct().ToList();

        internal static void RefuseLost(OracleEditTable table, IReadOnlyList<TableChange> changes, IReadOnlySet<Rune> lost)
        {
            foreach (var (index, column, value) in ThroughServerSet(table, changes))
            {
                if (value.EnumerateRunes().Any(lost.Contains))
                {
                    throw TableChangeRules.NotAsTyped(index, column, $"it has a character that the server's character set ({table.Charset}) doesn't have");
                }
            }
        }

        private static IEnumerable<(int Index, string Column, string Value)> ThroughServerSet(OracleEditTable table, IReadOnlyList<TableChange> changes)
            => from i in Enumerable.Range(0, changes.Count)
               from cell in changes[i].Cells
               let column = table.ByName[cell.Column]
               where cell.Value is not null && !column.IsNational && column.Kind is OracleEditKind.Text or OracleEditKind.LargeText or OracleEditKind.Json
               select (i, cell.Column, cell.Value);

        // ---- Times in a region ----

        // The new values with a region's name in the place of an offset, for the server to look up (OracleTableEditor.CheckRegionsAsync).
        internal static IReadOnlyList<(int Index, string Column, string Text)> InRegions(OracleEditTable table, IReadOnlyList<TableChange> changes)
            => (from i in Enumerable.Range(0, changes.Count)
                from cell in changes[i].Cells
                let column = table.ByName[cell.Column]
                where cell.Value is not null && column.Kind == OracleEditKind.TimestampTz
                let text = OracleEditValue.Read(column, cell.Value!).Text!
                where OracleEditValue.HasRegion(text)
                select (i, cell.Column, OracleEditValue.Sent(column, text))).ToList();

        // ---- The review script ----

        internal const string RowChanged = "The row was changed or deleted since it was loaded";

        // Does what Apply does, as far as a script can: the same statements in one transaction. With its COMMIT the app's Run takes the whole script for one
        // transaction too, and an error rolls it back.
        internal static string Script(OracleEditTable table, IReadOnlyList<TableChange> changes)
        {
            var script = new StringBuilder();
            script.Append(CultureInfo.InvariantCulture, $"-- {changes.Count} change(s) to {OracleIdentifier.InComment(table.Written)}. Apply runs them in one transaction.\n");
            script.Append("-- Apply also undoes everything when an UPDATE or a DELETE finds no row, because the row was changed or deleted since it was loaded.\n");
            script.Append("-- This script doesn't check that: it commits all the same.\n");
            if (changes.Any(change => change.Kind == TableChangeKind.Update && OverwrittenJson(table, change).Any()))
            {
                script.Append("-- An UPDATE of JSON also finds no row when the stored JSON has dates, binary data or floating-point numbers, which Apply doesn't overwrite.\n");
            }
            // A blank line between the groups (deletes, updates, inserts).
            foreach (var group in Statements(table, changes, literals: true).GroupBy(statement => statement.Kind))
            {
                script.Append('\n');
                foreach (var statement in group)
                {
                    script.Append(statement.Sql).Append(";\n");
                }
            }
            return script.Append("\nCOMMIT;").ToString();
        }
    }
}

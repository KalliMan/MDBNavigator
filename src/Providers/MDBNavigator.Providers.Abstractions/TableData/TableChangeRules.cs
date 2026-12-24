using System.Globalization;

namespace MDBNavigator.Providers.Abstractions.TableData
{
    // The rules of Edit Data that are the same for every database type, and their words, in one place: what a list of changes must look
    // like before a statement is made of it. Each provider's Validate calls them for every change in this order, with its own checks of
    // the values in between: a refusal names the first thing that is wrong, so the order is part of what the user reads.
    // What differs stays with the provider: why a table or a column can't be changed, in its own words, and everything about a value.
    // A broken rule is an InvalidScriptException, whose message goes to the user as it is.
    public static class TableChangeRules
    {
        public const string NoPrimaryKey = "The table has no primary key, so its rows can't be changed here.";

        // How every message about one change begins. changeIndex: 0-based, in the list as it was sent; the user counts from 1.
        public static string Prefix(int changeIndex) => string.Create(CultureInfo.InvariantCulture, $"Change {changeIndex + 1}: ");

        // The table's rows can be changed at all. readOnlyReason: the provider's own, complete; null when nothing but a missing key
        // stands in the way.
        public static void CheckTable(int keyColumnCount, string? readOnlyReason)
        {
            if (keyColumnCount == 0 || readOnlyReason is not null)
            {
                throw new InvalidScriptException(readOnlyReason ?? NoPrimaryKey);
            }
        }

        // A change's key: none for an insert; for an update or a delete one value for each column of the table's key. What the values
        // are is for the provider to check, after this.
        public static void CheckKey(int changeIndex, TableChange change, int keyColumnCount)
        {
            var prefix = Prefix(changeIndex);
            if (change.Kind == TableChangeKind.Insert)
            {
                if (change.Key is not null)
                {
                    throw new InvalidScriptException(prefix + "a key is only for updates and deletes.");
                }
                return;
            }

            if (change.Key is null)
            {
                throw new InvalidScriptException(prefix + "an update or delete needs the row's key.");
            }
            if (change.Key.Count != keyColumnCount)
            {
                throw new InvalidScriptException(prefix + string.Create(CultureInfo.InvariantCulture, $"the key has {change.Key.Count} values, the table's key has {keyColumnCount}."));
            }
            // A primary key value is never NULL (in SQLite it can be, and such rows aren't offered for a change), so a missing one is
            // a mistake in the request.
            if (change.Key.Any(v => v is null))
            {
                throw new InvalidScriptException(prefix + "a key value can't be missing.");
            }
        }

        // The column a cell names: it exists, it can be changed, and the change names it once. What the cell's values are is for the
        // provider to check, after this.
        // columns: the table's, by their exact names. readOnlyReason: why a column can't be changed, in the provider's words; null
        // when it can. named: the columns the change's earlier cells named; a new set with exact names (StringComparer.Ordinal) for
        // every change.
        public static TColumn CheckColumn<TColumn>(int changeIndex, CellChange cell, IReadOnlyDictionary<string, TColumn> columns,
            Func<TColumn, string?> readOnlyReason, ISet<string> named)
        {
            var prefix = Prefix(changeIndex);
            if (!columns.TryGetValue(cell.Column, out var column))
            {
                throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" does not exist.");
            }
            if (readOnlyReason(column) is { } reason)
            {
                throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" can't be changed ({reason}).");
            }
            if (!named.Add(cell.Column))
            {
                throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" appears twice.");
            }
            return column;
        }

        // How many cells a change has: an update at least one, a delete none. An insert may have none: the row then takes its defaults.
        public static void CheckCellCount(int changeIndex, TableChange change)
        {
            if (change.Kind == TableChangeKind.Update && change.Cells.Count == 0)
            {
                throw new InvalidScriptException(Prefix(changeIndex) + "an update must change at least one column.");
            }
            if (change.Kind == TableChangeKind.Delete && change.Cells.Count > 0)
            {
                throw new InvalidScriptException(Prefix(changeIndex) + "a delete has no column values.");
            }
        }

        // The refusal of a new value that the column would not keep as it was typed. problem: the provider's reason, which never
        // repeats the value.
        public static InvalidScriptException NotAsTyped(int changeIndex, string column, string problem)
            => new(Prefix(changeIndex) + $"the value for \"{column}\" can't be saved as it was typed: {problem}.");

        // The refusal of a key value or an old value that the tab can't have shown for this column: a mistake in the request.
        public static InvalidScriptException NotLoaded(int changeIndex, string column)
            => new(Prefix(changeIndex) + $"the loaded value of \"{column}\" isn't one this column can have.");

        // An update that gives its row the key another updated row was loaded with. While both rows are there, the primary key refuses
        // it. But when someone else has deleted the other row, it goes through, and the other update would then find this row under
        // its key. So it is refused; one after the other they work.
        // Only after every change has passed the checks above, the provider's included: the keys are complete then, and every value
        // can be read. For the providers that check values themselves; PostgreSQL compares them on the server.
        // keyColumns: in key order. name: a column's exact name. loaded and typed: a key value as it was loaded (of the change with
        // this index) or as it was typed, in the form in which the same value is always the same text, which is each provider's own.
        public static void RefuseTakenKeys<TColumn>(IReadOnlyList<TableChange> changes, IReadOnlyList<TColumn> keyColumns, Func<TColumn, string> name,
            Func<int, TColumn, string, string> loaded, Func<TColumn, string, string> typed)
        {
            // The values' lengths keep ("ab", "c") and ("a", "bc") apart.
            static string KeyText(IEnumerable<string> values)
                => string.Concat(values.Select(value => string.Create(CultureInfo.InvariantCulture, $"{value.Length}:{value}")));

            var loadedKeys = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < changes.Count; i++)
            {
                if (changes[i].Kind == TableChangeKind.Update)
                {
                    loadedKeys.TryAdd(KeyText(keyColumns.Select((column, k) => loaded(i, column, changes[i].Key![k]))), i);
                }
            }
            for (var i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                if (change.Kind != TableChangeKind.Update || !change.Cells.Any(cell => keyColumns.Any(column => name(column) == cell.Column)))
                {
                    continue;
                }
                var newKey = KeyText(keyColumns.Select((column, k) =>
                    change.Cells.FirstOrDefault(cell => cell.Column == name(column)) is { Value: { } value } ? typed(column, value) : loaded(i, column, change.Key![k])));
                if (loadedKeys.TryGetValue(newKey, out var other) && other != i)
                {
                    throw new InvalidScriptException(Prefix(i) + string.Create(CultureInfo.InvariantCulture,
                        $"it gives the row the key of the row in change {other + 1}. Apply one of the two first, then the other."));
                }
            }
        }
    }
}

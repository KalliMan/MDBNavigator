using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using System.Globalization;
using System.Text;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // The SQL text of Import CSV, and which columns it writes. Pure. The script and the import share how a value is written
    // (MySqlImportColumn), so both store the same.
    internal static class MySqlTableImportSql
    {
        // InnoDB's limit for one table.
        internal const int MaxColumns = 1017;
        private const int MaxNameLength = 64;

        // Rows in one INSERT of the script. More would make one huge statement; fewer, a long script.
        private const int RowsPerInsert = 100;

        // ---- The columns, in the order of the file's values ----

        internal static List<MySqlImportColumn> NewColumns(TableImportSpec spec, bool isMariaDb, bool takesDeepJson = false)
        {
            if (spec.Columns.Count > MaxColumns)
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                    $"A table can have at most {MaxColumns:N0} columns in MySQL and MariaDB, and {spec.Columns.Count:N0} were chosen."));
            }
            foreach (var name in spec.Columns.Select(column => column.Name).Prepend(spec.Table))
            {
                if (name.EnumerateRunes().Count() > MaxNameLength)
                {
                    throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture, $"The name \"{name}\" is longer than {MaxNameLength} characters, the limit of MySQL and MariaDB."));
                }
                // Names are utf8mb3: MySQL would write ? for such a character, without a word (MySqlNewTable).
                if (name.Any(char.IsSurrogate))
                {
                    throw new InvalidScriptException($"The name \"{name}\" has a character that MySQL and MariaDB don't allow in names, such as an emoji.");
                }
            }
            return spec.Columns.Select(column => new MySqlImportColumn(column.Name, column.Type ?? throw new InvalidOperationException($"Column {column.Name} has no type."), isMariaDb, takesDeepJson)).ToList();
        }

        internal static List<MySqlImportColumn> ExistingColumns(TableImportSpec spec, MySqlCopyTable table)
        {
            if (!table.CanRollBack)
            {
                throw new InvalidScriptException($"The table {table.Name} uses the storage engine {table.Info.Engine ?? "unknown"}, which can't undo an import that fails half-way. Import into a new table instead.");
            }
            return spec.Columns.Select(wanted =>
            {
                // The servers compare column names without case.
                var column = table.Columns.FirstOrDefault(column => column.Name.Equals(wanted.Name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidScriptException($"Table {table.Name} has no column named {wanted.Name}.");
                return MySqlImportColumn.Problem(column) is { } problem ? throw new InvalidScriptException(problem) : new MySqlImportColumn(column, table.Server.IsMariaDb, table.Server.TakesDeepJson);
            }).ToList();
        }

        // ---- The table ----

        // The mode in which a new table is made and filled: that of an apply, without MariaDB's ORACLE, in which a date is a datetime.
        internal static string NewTableSqlMode(string sessionMode)
            => string.Join(",", MySqlTableEdits.ApplySqlMode(sessionMode).Split(',').Where(word => !word.Equals("ORACLE", StringComparison.OrdinalIgnoreCase)));

        // All columns take NULL, no key and no defaults: the file only says what the values look like. isUtf8: whether the database's own
        // character set is utf8mb4; then the table gets its collation, and otherwise a character set that has every character.
        internal static string CreateTable(string name, IReadOnlyList<MySqlImportColumn> columns, bool isUtf8)
            => $"CREATE TABLE {Quote(name)} (\n    {string.Join(",\n    ", columns.Select(Definition))}\n) ENGINE=InnoDB{(isUtf8 ? "" : " DEFAULT CHARACTER SET utf8mb4")}";

        internal static string Definition(MySqlImportColumn column) => $"{column.Edit.Quoted} {column.NewType} NULL";

        // ---- The script ----

        // What Import does, with the first rows as literals. rows: the texts that MySqlImportColumn.Read gave for them, all read before,
        // so that a new decimal column has its type. filled: null for a new table.
        internal static string Script(string table, IReadOnlyList<MySqlImportColumn> columns, IReadOnlyList<string?[]> rows, bool moreRows, string sessionMode, bool isUtf8, MySqlFilledColumns? filled)
        {
            var isNew = filled is null;
            var count = rows.Count.ToString("N0", CultureInfo.InvariantCulture);
            var script = new StringBuilder($"-- Import into {InComment(Quote(table))}: ");
            script.Append(moreRows ? $"the first {count} rows of the file. Import sends every row.\n" : $"{count} rows.\n");
            if (isNew)
            {
                script.Append("-- MySQL can't undo a CREATE TABLE, so after an error this script leaves the table, without rows.\n")
                    .Append("-- Import leaves nothing: it fills the table under a temporary name and renames it at the end.\n");
                if (moreRows && columns.Any(column => column.Edit.Kind == MySqlEditKind.Decimal))
                {
                    script.Append("-- Import makes a decimal column wider than here if a later row needs it.\n");
                }
            }
            var givesZero = Enumerable.Range(0, columns.Count).Any(i => columns[i].Edit.IsAutoIncrement && rows.Any(row => row[i] == "0"));
            script.Append(MySqlTableEdits.ScriptModes("the import", sessionMode, givesZero));
            if (isNew && sessionMode.Split(',').Contains("ORACLE"))
            {
                script.Append("-- As in the import: in the mode ORACLE a date would be a datetime.\nSET SESSION sql_mode = REPLACE(@@SESSION.sql_mode, 'ORACLE', SPACE(0));\n");
            }
            if (filled is { InUtc: true })
            {
                script.Append("-- Timestamps are written in UTC. A trigger or a default that uses the current time gets it in UTC too.\n")
                    .Append(CultureInfo.InvariantCulture, $"SET {MySqlTableEdits.ZoneVariable} = COALESCE({MySqlTableEdits.ZoneVariable}, @@SESSION.time_zone);\n")
                    .Append(filled.Fills.Count > 0 ? MySqlTableCopySql.KeepNowSql + ";\n" : "")
                    .Append(CultureInfo.InvariantCulture, $"SET SESSION time_zone = '{MySqlTableEdits.Utc}';\n");
            }
            if (isNew)
            {
                script.Append('\n').Append(CreateTable(table, columns, isUtf8)).Append(";\n");
            }

            script.Append("\nSTART TRANSACTION;\n");
            var fills = filled?.Fills ?? [];
            var names = string.Join(", ", columns.Select(column => column.Edit.Quoted).Concat(fills.Select(fill => Quote(fill.Target))));
            foreach (var chunk in rows.Chunk(RowsPerInsert))
            {
                script.Append(CultureInfo.InvariantCulture, $"\nINSERT INTO {Quote(table)} ({names}) VALUES\n")
                    .AppendJoin(",\n", chunk.Select(row => "    (" + string.Join(", ", row.Select((text, i) => columns[i].Literal(text)).Concat(fills.Select(fill => fill.Value))) + ")"))
                    .Append(";\n");
            }
            script.Append("\nCOMMIT;");
            if (filled is { InUtc: true })
            {
                script.Append(CultureInfo.InvariantCulture, $"\nSET SESSION time_zone = {MySqlTableEdits.ZoneVariable};\nSET {MySqlTableEdits.ZoneVariable} = NULL;");
            }
            return script.ToString();
        }
    }
}

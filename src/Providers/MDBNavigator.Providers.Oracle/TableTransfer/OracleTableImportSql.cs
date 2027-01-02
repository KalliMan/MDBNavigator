using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Oracle
{
    // The SQL text of an import, and which columns it writes. Pure. The script and the import share how a value is written (OracleImportColumn), so both store the same.
    internal static partial class OracleTableImportSql
    {
        internal const int MaxColumns = 1000;

        // ---- The columns, in the order of the file's values ----

        internal static List<OracleImportColumn> NewColumns(TableImportSpec spec, OracleSession session, OracleServerInfo server)
        {
            if (spec.Columns.Count > MaxColumns)
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture, $"A table can have at most {MaxColumns:N0} columns in Oracle, and {spec.Columns.Count:N0} were chosen."));
            }
            return spec.Columns.Select(column => new OracleImportColumn(column.Name, column.Type ?? throw new InvalidOperationException($"Column {column.Name} has no type."), session, server)).ToList();
        }

        internal static List<OracleImportColumn> ExistingColumns(TableImportSpec spec, OracleCopyTable table)
        {
            if (table.WriteProblem is { } reason)
            {
                throw new InvalidScriptException($"{table.Name} {reason}, so no rows can be added to it.");
            }
            return spec.Columns.Select(wanted =>
            {
                var column = table.Columns.FirstOrDefault(column => column.Name == wanted.Name) ?? throw new InvalidScriptException($"Table {table.Name} has no column named {wanted.Name}.");
                return OracleImportColumn.Problem(column) is { } problem ? throw new InvalidScriptException(problem) : new OracleImportColumn(column, table.Session);
            }).ToList();
        }

        // ---- The table ----

        // All columns take NULL, no key and no defaults: the file only says what the values look like. name: as it is written in SQL.
        internal static string CreateTable(string name, IReadOnlyList<OracleImportColumn> columns)
            => $"CREATE TABLE {name} (\n    {string.Join(",\n    ", columns.Select(column => $"{column.Edit.Written} {column.NewType}"))}\n)";

        // ---- The script ----

        // What the import does, with the first rows as literals. rows: the texts that OracleImportColumn.Read gave for them.
        internal static string Script(string table, IReadOnlyList<OracleImportColumn> columns, IReadOnlyList<string?[]> rows, bool moreRows, bool isNew)
        {
            var name = OracleIdentifier.Write(table);
            var count = rows.Count.ToString("N0", CultureInfo.InvariantCulture);
            var script = new StringBuilder($"-- Import into {OracleIdentifier.InComment(name)}: ");
            script.Append(moreRows ? $"the first {count} rows of the file. Import sends every row.\n" : $"{count} rows.\n");
            if (isNew)
            {
                script.Append("-- Oracle saves a CREATE TABLE at once, so after an error this script leaves the table, without rows.\n")
                    .Append("-- Import leaves nothing: it fills the table under a temporary name and renames it at the end.\n\n")
                    .Append(CreateTable(name, columns)).Append(";\n");
            }
            script.Append('\n');
            var names = string.Join(", ", columns.Select(column => column.Edit.Written));
            // One row each: several in one VALUES are only for 23 and later.
            foreach (var row in rows)
            {
                script.Append(CultureInfo.InvariantCulture, $"INSERT INTO {name} ({names})\nVALUES ({string.Join(", ", row.Select((text, i) => columns[i].Literal(text)))});\n");
            }
            return script.Append("\nCOMMIT;").ToString();
        }

        // ---- Errors ----

        // The column that Oracle's message names, if it is one of these: "SMOKE"."FILM"."TITLE".
        internal static string? ColumnIn(string message, IEnumerable<string> columns)
            => NamedColumn().Match(message) is { Success: true } match && columns.Contains(match.Groups[1].Value) ? match.Groups[1].Value : null;

        [GeneratedRegex("\"[^\"]+\"\\.\"[^\"]+\"\\.\"([^\"]+)\"", RegexOptions.CultureInvariant)]
        private static partial Regex NamedColumn();
    }
}

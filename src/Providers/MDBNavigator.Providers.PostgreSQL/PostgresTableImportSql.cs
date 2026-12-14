using MDBNavigator.Providers.Abstractions.TableImport;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    // The SQL text of Import CSV. Pure, so it is tested without a database. Names are always quoted (the copier's
    // QuoteIdentifier, QualifiedName and ColumnList); a column type only comes from the fixed ImportColumnType list, never
    // from request text; a value goes into SQL text only as a literal in the script, never into the real import (COPY).
    internal static class PostgresTableImportSql
    {
        // Rows in one INSERT of the script. More would make one huge statement; fewer, a long script.
        private const int RowsPerInsert = 100;

        internal static string TypeName(ImportColumnType type) => type switch
        {
            ImportColumnType.Text => "text",
            ImportColumnType.Integer => "integer",
            ImportColumnType.BigInt => "bigint",
            ImportColumnType.Numeric => "numeric",
            ImportColumnType.Boolean => "boolean",
            ImportColumnType.Date => "date",
            ImportColumnType.Timestamp => "timestamp",
            ImportColumnType.TimestampTz => "timestamptz",
            ImportColumnType.Uuid => "uuid",
            ImportColumnType.Jsonb => "jsonb",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown column type."),
        };

        // All columns nullable, no primary key and no defaults: the file only says what the values look like.
        internal static string CreateTable(string schema, string table, IReadOnlyList<ImportColumn> columns)
        {
            var lines = columns.Select(c =>
            {
                if (c.Type is not { } type)
                {
                    throw new InvalidOperationException($"Column {c.Name} has no type.");
                }
                return $"{PostgresTableCopySql.QuoteIdentifier(c.Name)} {TypeName(type)}";
            });
            return $"create table {PostgresTableCopySql.QualifiedName(schema, table)} (\n    {string.Join(",\n    ", lines)}\n);";
        }

        // Text format, the default: tab between values, \N for NULL, backslash sequences for the characters it treats as
        // structure (see AppendCopyLine).
        internal static string CopyIn(string schema, string table, IReadOnlyList<ImportColumn> columns)
            => PostgresTableCopySql.CopyIn(schema, table, columns.Select(c => c.Name).ToList());

        // One row as COPY text: values joined by tab, the line ended by LF. The four characters COPY reads as structure
        // become backslash sequences, so a value with a tab or a line break stays one value; nothing else changes.
        internal static void AppendCopyLine(StringBuilder text, string?[] values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                if (i > 0)
                {
                    text.Append('\t');
                }

                var value = values[i];
                if (value is null)
                {
                    text.Append("\\N");
                    continue;
                }

                foreach (var ch in value)
                {
                    switch (ch)
                    {
                        case '\\': text.Append("\\\\"); break;
                        case '\t': text.Append("\\t"); break;
                        case '\n': text.Append("\\n"); break;
                        case '\r': text.Append("\\r"); break;
                        default: text.Append(ch); break;
                    }
                }
            }
            text.Append('\n');
        }

        // The copier's SetSequenceSql with literals instead of parameters, so it runs on its own and reads in a script.
        // Moves an identity column's sequence to the column's highest value; only when there are values and the sequence
        // counts up.
        internal static string MoveSequence(string schema, string table, string column)
        {
            var qualified = PostgresTableCopySql.QualifiedName(schema, table);
            return string.Join("\n",
                "select pg_catalog.setval(s.seq, m.maxval)",
                $"from (select pg_catalog.pg_get_serial_sequence({PostgresSqlLiteral.For(qualified)}, {PostgresSqlLiteral.For(column)})::regclass as seq) s",
                "join pg_catalog.pg_sequence ps on ps.seqrelid = s.seq",
                $"cross join (select max({PostgresTableCopySql.QuoteIdentifier(column)}) as maxval from {qualified}) m",
                "where m.maxval is not null and ps.seqincrement > 0;");
        }

        // What Import runs, for the user to read: the same steps, with the first rows as INSERT literals. overridingSystemValue:
        // a mapped column is GENERATED ALWAYS (COPY writes it anyway, INSERT needs to be told).
        internal static string Script(TableImportSpec spec, bool overridingSystemValue, IReadOnlyList<string> identityColumns,
            IReadOnlyList<string?[]> rows, bool moreRows)
        {
            var qualified = PostgresTableCopySql.QualifiedName(spec.Schema, spec.Table);
            var count = rows.Count.ToString("N0", CultureInfo.InvariantCulture);

            var script = new StringBuilder();
            script.Append(moreRows
                ? $"-- Import into {qualified}: the first {count} rows of the file. Import sends every row, with COPY."
                : $"-- Import into {qualified}: {count} rows.");
            script.Append("\nbegin;");

            if (spec.Mode == TableImportMode.Create)
            {
                script.Append("\n\n").Append(CreateTable(spec.Schema, spec.Table, spec.Columns));
            }

            var head = $"insert into {qualified} ({PostgresTableCopySql.ColumnList(spec.Columns.Select(c => c.Name))})"
                + (overridingSystemValue ? " overriding system value values" : " values");
            for (var start = 0; start < rows.Count; start += RowsPerInsert)
            {
                var chunk = rows.Skip(start).Take(RowsPerInsert)
                    .Select(row => "    (" + string.Join(", ", row.Select(PostgresSqlLiteral.For)) + ")");
                script.Append("\n\n").Append(head).Append('\n').Append(string.Join(",\n", chunk)).Append(';');
            }

            if (spec.Mode == TableImportMode.Append && rows.Count > 0)
            {
                foreach (var column in identityColumns)
                {
                    script.Append("\n\n").Append(MoveSequence(spec.Schema, spec.Table, column));
                }
            }

            script.Append("\n\ncommit;");
            return script.ToString();
        }
    }
}

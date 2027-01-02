using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // The server or the app refused a row. Row: from 1, in the order the rows were given. Column: when the error names one. Text: Oracle's own words, or the app's.
    internal sealed class OracleRowRefusedException(long row, string? column, string text, Exception? inner) : Exception(text, inner)
    {
        internal long Row => row;
        internal string? Column => column;
    }

    // Adds rows with one INSERT that the driver runs for a whole array of rows (spec, decision 18: never OracleBulkCopy, whose way past the SQL engine skips
    // triggers and saves by itself). In the caller's transaction, which also has to be undone after an error: of the array, the rows that were fine are in.
    internal sealed class OracleRowWriter
    {
        // In one statement. More rows are hardly faster (tried: 1,000 and 20,000 take about the same), and a Stop waits for the statement.
        internal const int MaxRows = 2000;
        internal const long MaxBytes = 4 * 1024 * 1024;

        private readonly OracleGuardedTransaction _transaction;
        private readonly OracleSession _session;
        private readonly string _table;
        private readonly IReadOnlyList<OracleWrite> _writes;
        // What the server said about characters, each once.
        private readonly HashSet<Rune> _asked = [];
        private readonly HashSet<Rune> _lost = [];

        // Why no rows go into a column, a table or a schema of this name; null when they do. The driver looks for the parameters of a statement by itself and takes -- for the
        // start of a comment, also inside a name in quotes. It then finds none of those behind it, whatever line they stand on (ORA-01008, tried).
        internal static string? NameProblem(string what, string name)
            => name.Contains("--", StringComparison.Ordinal) ? $"The {what} name has two hyphens in a row (--), and Oracle's driver can't add rows then." : null;

        // table: as it is written in SQL, with its schema.
        internal OracleRowWriter(OracleClient client, OracleGuardedTransaction transaction, string table, IReadOnlyList<OracleWrite> writes)
        {
            if ((NameProblem("schema", client.OpenSchema) ?? NameProblem("table", table) ?? writes.Select(write => NameProblem("column", write.Column) is { } problem ? $"Column {write.Column}: {problem}" : null).FirstOrDefault(problem => problem is not null)) is { } refused)
            {
                throw new InvalidScriptException(refused);
            }
            _transaction = transaction;
            _session = client.Session;
            _table = table;
            _writes = writes;
        }

        internal long Written { get; private set; }

        // Whether anything was sent that can have run a trigger.
        internal bool HasSent { get; private set; }

        // values: in the order of the writes; null for NULL. Without a time limit: a row can wait for another session's, and Stop ends that.
        internal async Task WriteAsync(IReadOnlyList<object?[]> rows, CancellationToken ct)
        {
            await CheckCharactersAsync(rows, ct);
            for (var (start, end) = (0, 0); start < rows.Count; start = end)
            {
                // Rows with an empty CLOB in the same columns go together.
                var empty = Empty(rows[start]);
                for (end = start + 1; end < rows.Count && Empty(rows[end]) == empty;)
                {
                    end++;
                }
                var command = Command(rows, start, end, empty);
                HasSent = true;
                try
                {
                    await _transaction.ChangeAsync(command, 0, ct);
                }
                catch (OracleStatementException ex) when (ex.ArrayIndex is not null || end - start == 1)
                {
                    throw new OracleRowRefusedException(Written + (ex.ArrayIndex ?? 0) + 1, OracleTableImportSql.ColumnIn(ex.Message, _writes.Select(write => write.Column)), ex.Message, ex);
                }
                Written += end - start;
            }
        }

        // A letter for each column that can hold an empty value.
        private string Empty(object?[] row)
            => string.Concat(_writes.Select((write, i) => write.EmptyValue is null ? "" : row[i] is "" or byte[] { Length: 0 } ? "e" : "v"));

        private OracleCommand Command(IReadOnlyList<object?[]> rows, int start, int end, string empty)
        {
            var (values, parameters) = (new List<string>(), new List<OracleParameter>());
            var large = 0;
            for (var i = 0; i < _writes.Count; i++)
            {
                var write = _writes[i];
                if (write.EmptyValue is { } emptyValue && empty[large++] == 'e')
                {
                    values.Add(emptyValue);
                    continue;
                }
                var column = new object[end - start];
                var zones = write.HasZone ? new object[end - start] : null;
                for (var r = start; r < end; r++)
                {
                    var value = rows[r][i];
                    if (zones is not null)
                    {
                        zones[r - start] = (object?)(value as OracleZoned)?.Zone ?? DBNull.Value;
                        value = (value as OracleZoned)?.Utc;
                    }
                    column[r - start] = value ?? DBNull.Value;
                }
                var name = string.Create(CultureInfo.InvariantCulture, $"p{i}");
                var sql = write.Value.Replace(":p", ":" + name);
                parameters.Add(new OracleParameter(name, write.Type) { Value = column });
                if (zones is not null)
                {
                    var zone = string.Create(CultureInfo.InvariantCulture, $"z{i}");
                    sql = sql.Replace(":z", ":" + zone);
                    parameters.Add(new OracleParameter(zone, OracleDbType.Varchar2) { Value = zones });
                }
                values.Add(sql);
            }
            var command = _transaction.Command($"INSERT INTO {_table} ({string.Join(", ", _writes.Select(write => write.Written))})\nVALUES ({string.Join(", ", values)})", parameters);
            command.ArrayBindCount = end - start;
            return command;
        }

        // A character that the server's set doesn't have would become another one, without an error.
        private async Task CheckCharactersAsync(IReadOnlyList<object?[]> rows, CancellationToken ct)
        {
            if (_session.IsUnicode || !_writes.Any(write => write.InServerSet))
            {
                return;
            }
            var texts = from r in Enumerable.Range(0, rows.Count)
                        from i in Enumerable.Range(0, _writes.Count)
                        where _writes[i].InServerSet && rows[r][i] is string text && !System.Text.Ascii.IsValid(text)
                        select (Row: r, Column: i, Text: (string)rows[r][i]!);
            var doubtful = texts.ToList();
            var unknown = doubtful.SelectMany(cell => cell.Text.EnumerateRunes()).Where(rune => !rune.IsAscii && !_asked.Contains(rune)).Distinct().ToList();
            _lost.UnionWith(await OracleCharacters.LostAsync(unknown, (sql, parameter) => _transaction.QueryAsync(_transaction.Command(sql, [parameter]),
                (_, reader) => reader.Read() && !reader.IsDBNull(0) ? reader.GetString(0) : null, OracleCommands.TimeoutSeconds, ct)));
            _asked.UnionWith(unknown);
            if (_lost.Count > 0 && doubtful.FirstOrDefault(cell => cell.Text.EnumerateRunes().Any(_lost.Contains)) is { Text: not null } found)
            {
                throw new OracleRowRefusedException(Written + found.Row + 1, _writes[found.Column].Column,
                    $"the value for {_writes[found.Column].Written} has a character that the server's character set ({_session.Charset}) doesn't have", null);
            }
        }
    }
}

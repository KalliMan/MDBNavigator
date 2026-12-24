using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using MySqlConnector;
using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;

namespace MDBNavigator.Providers.MySql
{
    // Writes the rows of a file into a table, as they arrive: every value is read by Edit Data's rules (MySqlImportColumn), and the rows
    // go in with the table copy's INSERT statements (MySqlRowWriter), in strict mode, where any warning ends the import. The table, the
    // transaction and the end are MySqlTableFill's, as in a copy.
    internal sealed class MySqlTableImporter : ITableImporter
    {
        private readonly MySqlClient _client;
        private readonly MySqlConnection _connection;

        public MySqlTableImporter(MySqlClient client)
        {
            _client = client;
            _connection = client.Connection;
        }

        // The rows take the same checks as Import's. Nothing is written to the database.
        public async Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
        {
            CheckSchema(spec);
            await ExecuteAsync(_client.Server.AllRowsSql, ct);
            var session = await MySqlCopyCatalog.SessionAsync(_connection, ct);
            // As in the import: the server's answers about values, and the driver's parameters, depend on the mode.
            await ExecuteAsync($"SET SESSION sql_mode = '{MySqlTableEdits.ApplySqlMode(session.SqlMode).Replace("'", "''")}'", ct);
            List<MySqlImportColumn> columns;
            MySqlFilledColumns? filled = null;
            if (spec.Mode == TableImportMode.Create)
            {
                columns = MySqlTableImportSql.NewColumns(spec, _client.Server.IsMariaDb, _client.Server.TakesDeepJson);
                await MySqlNewTable.CheckNameAsync(_connection, spec.Table, ct);
            }
            else
            {
                var table = await MySqlCopyCatalog.ReadTableAsync(_connection, _client.Server, spec.Table, isSource: false, ct)
                    ?? throw new DatabaseObjectNotFoundException($"Table {spec.Table} was not found in {_connection.Database}.");
                columns = MySqlTableImportSql.ExistingColumns(spec, table);
                filled = Filled(table, columns);
            }
            var texts = new List<string?[]>(rows.Count);
            await foreach (var row in ReadAsync(columns, rows.ToAsyncEnumerable(), session.MaxAllowedPacket, ct))
            {
                texts.Add(row);
            }
            return MySqlTableImportSql.Script(spec.Table, columns, texts, moreRows, session.SqlMode, await IsUtf8Async(_connection, ct), filled);
        }

        public async Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default)
        {
            CheckSchema(spec);
            var fill = new MySqlTableFill(_client, spec.Table, "import", ct);
            string? temporaryName = null;
            try
            {
                List<MySqlImportColumn> columns;
                MySqlRowWriter writer;
                long maxPacket;
                IReadOnlyList<(string Target, string Value)> fills = [];
                if (spec.Mode == TableImportMode.Create)
                {
                    columns = MySqlTableImportSql.NewColumns(spec, _client.Server.IsMariaDb, _client.Server.TakesDeepJson);
                    var (session, table) = await fill.OpenNewAsync(MySqlTableImportSql.NewTableSqlMode);
                    temporaryName = table.TemporaryName;
                    maxPacket = session.MaxAllowedPacket;
                    await fill.MakeAsync(table, MySqlTableImportSql.CreateTable(temporaryName, columns, await IsUtf8Async(_connection, ct)));
                    writer = await fill.OpenWriterAsync(columns.Select(column => column.Edit.Name), maxPacket, null, false);
                }
                else
                {
                    var (session, table) = await fill.OpenExistingAsync(MySqlTableEdits.ApplySqlMode);
                    maxPacket = session.MaxAllowedPacket;
                    columns = MySqlTableImportSql.ExistingColumns(spec, table);
                    var filled = Filled(table, columns);
                    if (filled.InUtc)
                    {
                        await fill.ToUtcAsync();
                    }
                    fills = filled.Fills;
                    writer = await fill.OpenWriterAsync(columns.Select(column => column.Edit.Name).Concat(fills.Select(value => value.Target)), maxPacket, filled.Computed, filled.AreShortNamesSure);
                }

                long count = 0;
                var types = columns.Select(column => column.NewType).ToArray();
                await foreach (var texts in ReadAsync(columns, rows, maxPacket, ct))
                {
                    count++;
                    for (var i = 0; i < columns.Count; i++)
                    {
                        // A new decimal column that needs more digits, for this row or for one that was read ahead. The rows already there
                        // fit: the type never gets narrower than what they need. Those that wait in the writer fit too.
                        if (columns[i].NewType != types[i])
                        {
                            types[i] = columns[i].NewType;
                            await fill.ExecuteAsync($"ALTER TABLE {MySqlIdentifier.Quote(temporaryName!)} MODIFY {MySqlTableImportSql.Definition(columns[i])}");
                        }
                    }
                    writer.BeginRow();
                    for (var i = 0; i < columns.Count; i++)
                    {
                        columns[i].Write(writer, texts[i]);
                    }
                    foreach (var (_, value) in fills)
                    {
                        writer.Value(value);
                    }
                    await writer.EndRowAsync(ct);
                }
                await writer.FlushAsync(ct);
                await fill.SaveAsync(count);
                return count;
            }
            catch (Exception ex)
            {
                // Asked before anything else is sent.
                var isBroken = _connection.State != ConnectionState.Open;
                var kept = await fill.UndoAsync(ex);
                if (ct.IsCancellationRequested)
                {
                    throw kept is null ? new OperationCanceledException(ct) : new ChangesKeptException(kept, ex);
                }
                if (Failure(ex, isBroken, kept, fill, temporaryName is null ? text => text : text => text.Replace(temporaryName, spec.Table)) is { } failure)
                {
                    throw failure;
                }
                throw;
            }
        }

        // What the caller gets instead of the exception; null for one that passes as it is: a problem with the file or the request, and
        // what MySqlTableFill already explained. named: puts the table's name where the server names the temporary one.
        private static TableImportFailedException? Failure(Exception ex, bool isBroken, string? kept, MySqlTableFill fill, Func<string, string> named) => ex switch
        {
            ChangesKeptException => null,
            TableImportFailedException { Kept: null } refused => kept is null ? null : new(refused.Row, refused.Column, refused.Message, refused) { Value = refused.Value, Kept = kept },
            // "At row 2" can be a row of a trigger's own statement, which ran for any of the rows sent together: no line then. Most wrong
            // values never get so far, because the app finds them itself and knows their line (there is no inner exception then).
            MySqlRowRefusedException { Row: not null, InnerException: not null } refused when fill.MayHaveTriggers => new(null, null,
                named(refused.Text) + (refused.Text.EndsWith('.') ? "" : ".") + NoLineHint, refused) { Kept = kept },
            MySqlRowRefusedException refused => new(refused.Row, refused.Column, named(refused.Text), refused) { Kept = kept },
            _ when isBroken => new(null, null, "The connection to the server broke during the import.", ex) { Kept = kept },
            MySqlException => new(null, null, named(new MySqlErrorDescriber().Describe(ex)), ex) { Kept = kept },
            // Before the first row it is a request that can't be done as asked.
            InvalidScriptException when fill.HasWriter => new(null, null, ex.Message, ex) { Kept = kept },
            _ => kept is null ? null : new(null, null, ex.Message, ex) { Kept = kept }
        };

        private const string NoLineHint = " The table has triggers, or may have some that this user can't see, so the line isn't known: this can be about a row that one of them wrote.";

        // ---- The values ----

        // While rows wait for the server's answers: at most so many, of so many characters and one row more.
        private const int RowsAhead = 100;
        private const int CharactersAhead = 1024 * 1024;
        // MySQL and MariaDB take 4,096 columns in one SELECT; a row can bring 1,017 questions.
        private const int QuestionsAhead = 1024;

        private sealed record Asked(long Row, int Column, string? Value, string Sql, string Text);

        // The rows as the server gets them. The first problem of the file ends it, in the order of its rows and columns. A row with a
        // value that only the server can judge (MySqlImportColumn.Question) waits, with those after it, so that one statement asks for
        // many: one for each value would take longer than the import (50,000 rows with such a number in a json: 50 s, and 3 s so).
        private async IAsyncEnumerable<string?[]> ReadAsync(List<MySqlImportColumn> columns, IAsyncEnumerable<string?[]> rows, long maxPacket, [EnumeratorCancellation] CancellationToken ct)
        {
            var (waiting, asked) = (new List<string?[]>(), new List<Asked>());
            var (count, characters) = (0L, 0L);
            await using var file = rows.GetAsyncEnumerator(ct);
            for (var more = true; more;)
            {
                ExceptionDispatchInfo? problem = null;
                try
                {
                    more = await file.MoveNextAsync();
                    if (more)
                    {
                        waiting.Add(Read(columns, file.Current, ++count, asked));
                        characters += waiting[^1].Sum(text => (long)(text?.Length ?? 0));
                    }
                }
                // What the server says about the rows before comes first.
                catch (Exception ex) when (asked.Count > 0)
                {
                    problem = ExceptionDispatchInfo.Capture(ex);
                }
                if (!more || problem is not null || waiting.Count >= RowsAhead || characters >= CharactersAhead || asked.Count >= QuestionsAhead)
                {
                    await AskAsync(columns, asked, maxPacket, ct);
                    asked.Clear();
                }
                problem?.Throw();
                if (asked.Count == 0)
                {
                    foreach (var row in waiting)
                    {
                        yield return row;
                    }
                    waiting.Clear();
                    characters = 0;
                }
            }
        }

        // One row's values, or its first problem. Adds what has to be asked.
        private static string?[] Read(List<MySqlImportColumn> columns, string?[] values, long row, List<Asked> asked)
        {
            var texts = new string?[columns.Count];
            for (var i = 0; i < texts.Length; i++)
            {
                (texts[i], var problem) = columns[i].Read(values[i]);
                if (problem is not null)
                {
                    throw Refused(columns[i], row, values[i], problem);
                }
                if (columns[i].Question(texts[i]) is { } question)
                {
                    asked.Add(new Asked(row, i, values[i], question.Sql, question.Text));
                }
            }
            return texts;
        }

        // Asks in the rows' order, with as few statements as max_allowed_packet lets it, and throws for the first problem.
        private async Task AskAsync(List<MySqlImportColumn> columns, List<Asked> asked, long maxPacket, CancellationToken ct)
        {
            for (var (first, next) = (0, 0); first < asked.Count; first = next)
            {
                await using var command = new MySqlCommand { Connection = _connection, CommandTimeout = 0 };
                var sql = new StringBuilder("SELECT ");
                for (var size = 0L; next < asked.Count; next++)
                {
                    var bytes = Encoding.UTF8.GetBytes(asked[next].Text);
                    // As the driver writes it: a quote and a backslash are doubled.
                    size += asked[next].Sql.Length + 32 + bytes.LongLength + bytes.AsSpan().Count((byte)'\'') + bytes.AsSpan().Count((byte)'\\');
                    if (size > maxPacket - 1024)
                    {
                        if (next > first)
                        {
                            break;
                        }
                        throw Refused(columns[asked[first].Column], asked[first].Row, asked[first].Value, MySqlImportColumn.TooLongToCheck);
                    }
                    var name = string.Create(CultureInfo.InvariantCulture, $"@mdbnav_{next}");
                    sql.Append(next == first ? "" : ", ").Append(asked[next].Sql.Replace(MySqlImportColumn.AskedText, name));
                    command.Parameters.Add(new MySqlParameter(name, bytes));
                }
                command.CommandText = sql.ToString();
                await using var answers = await command.ExecuteReaderAsync(ct);
                await answers.ReadAsync(ct);
                for (var i = first; i < next; i++)
                {
                    var column = columns[asked[i].Column];
                    if (column.Answered(asked[i].Text, answers.IsDBNull(i - first) ? null : answers.GetString(i - first)) is { } problem)
                    {
                        throw Refused(column, asked[i].Row, asked[i].Value, problem);
                    }
                }
            }
        }

        // The value stays out of the message, which can reach the log.
        private static TableImportFailedException Refused(MySqlImportColumn column, long row, string? value, string problem) => new(row, column.Edit.Name, problem + ".") { Value = value };

        private static MySqlFilledColumns Filled(MySqlCopyTable table, List<MySqlImportColumn> columns)
            => MySqlTableCopySql.Filled(table, columns.Select(column => column.Edit.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));

        // Whether a new table of this database gets utf8mb4 by itself. Not @@character_set_database: when the pool resets a connection,
        // MySQL gives that the server's value, whatever the database has.
        internal static async Task<bool> IsUtf8Async(MySqlConnection connection, CancellationToken ct)
            => await connection.ExecuteScalarAsync<string>(new CommandDefinition("SELECT DEFAULT_CHARACTER_SET_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = DATABASE()", commandTimeout: 0, cancellationToken: ct)) == "utf8mb4";

        // The schema is the connection's database, as for scripts and Edit Data.
        private void CheckSchema(TableImportSpec spec)
        {
            if (!string.Equals(spec.Schema, _connection.Database, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidScriptException("For MySQL and MariaDB the schema is the database: the two must be the same.");
            }
        }

        private async Task ExecuteAsync(string sql, CancellationToken ct)
        {
            await using var command = new MySqlCommand(sql, _connection) { CommandTimeout = 0 };
            await command.ExecuteNonQueryAsync(ct);
        }
    }
}

using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using Oracle.ManagedDataAccess.Types;
using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // Writes the rows of a file into a table, as they arrive: every value is read by Edit Data's rules (OracleImportColumn), and the rows go in as a copy's do
    // (OracleRowWriter). The table, the transaction and the end are OracleTableFill's, as in a copy.
    internal sealed class OracleTableImporter : ITableImporter
    {
        private readonly OracleClient _client;

        internal OracleTableImporter(OracleClient client) => _client = client;

        // The rows take the same checks as Import's. Nothing is written to the database.
        public async Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
        {
            Check(spec);
            var transaction = new OracleGuardedTransaction(_client.Connection, _client.Connections, _client.Session);
            try
            {
                List<OracleImportColumn> columns;
                if (spec.Mode == TableImportMode.Create)
                {
                    columns = OracleTableImportSql.NewColumns(spec, _client.Session, _client.Server);
                    await OracleNewTable.CheckNamesAsync(_client, transaction, spec.Table, spec.Columns.Select(column => column.Name), ct);
                }
                else
                {
                    columns = OracleTableImportSql.ExistingColumns(spec, await OracleCopyCatalog.ReadTargetAsync(transaction, _client.Session, spec.Schema, spec.Table, ct));
                }
                var texts = rows.Select((row, r) => Read(columns, row, r + 1)).ToList();
                return OracleTableImportSql.Script(spec.Table, columns, texts, moreRows, spec.Mode == TableImportMode.Create);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException("The server didn't answer in time.", ex);
            }
            finally
            {
                await transaction.EndAsync();
                if (transaction.StillBusy is { } busy)
                {
                    _client.DisposeAfter(busy);
                }
            }
        }

        public async Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default)
        {
            Check(spec);
            var fill = new OracleTableFill(_client, spec.Table, "import", ct);
            try
            {
                List<OracleImportColumn> columns;
                OracleIdentity? identity = null;
                if (spec.Mode == TableImportMode.Create)
                {
                    columns = OracleTableImportSql.NewColumns(spec, _client.Session, _client.Server);
                    var table = await fill.CheckNewAsync(spec.Columns.Select(column => column.Name), hasKey: false, hasIdentity: false);
                    await fill.MakeAsync(table, name => OracleTableImportSql.CreateTable($"{OracleIdentifier.Write(_client.OpenSchema)}.{name}", columns));
                }
                else
                {
                    var table = await fill.OpenExistingAsync();
                    columns = OracleTableImportSql.ExistingColumns(spec, table);
                    identity = OracleTableCopySql.WrittenIdentity(table, columns.Select(column => column.Edit.Written).ToList());
                }

                // A large value has to come after the others in the statement (OracleTableCopySql.InOrder).
                var order = Enumerable.Range(0, columns.Count).OrderBy(i => columns[i].Write.IsLarge).ToArray();
                var writer = fill.OpenWriter(order.Select(i => columns[i].Write).ToList());
                // Only whether numbers were written into the identity column: a table that has one exists, and its highest number is read from it. The driver can't
                // parse every number that the column takes (40 digits, tried).
                var isNumbered = false;
                var waiting = new List<object?[]>();
                var (row, bytes) = (0L, 0L);
                try
                {
                    await foreach (var values in rows.WithCancellation(ct))
                    {
                        var texts = Read(columns, values, ++row);
                        waiting.Add(order.Select(i => columns[i].Value(texts[i])).ToArray());
                        bytes += texts.Sum(text => 2L * (text?.Length ?? 0));
                        isNumbered |= identity is not null && texts[identity.Place] is not null;
                        if (waiting.Count >= OracleRowWriter.MaxRows || bytes >= OracleRowWriter.MaxBytes)
                        {
                            await SendAsync();
                        }
                    }
                }
                // What the server says about the rows before comes first.
                catch (Exception) when (waiting.Count > 0 && !ct.IsCancellationRequested)
                {
                    await SendAsync();
                    throw;
                }
                await SendAsync();
                if (await fill.SaveAsync(identity, isNumbered ? OracleDecimal.Zero : null) is { } note)
                {
                    await fill.EndAsync();
                    throw new ChangesKeptException(string.Create(CultureInfo.InvariantCulture, $"All {row} rows were imported. {note}"), null);
                }
                await fill.EndAsync();
                return row;

                async Task SendAsync()
                {
                    var some = waiting.ToList();
                    waiting.Clear();
                    bytes = 0;
                    await writer.WriteAsync(some, ct);
                }
            }
            catch (Exception ex)
            {
                var named = fill.Named(ex.Message);
                var kept = await fill.UndoAsync();
                if (ex is ChangesKeptException)
                {
                    throw;
                }
                if (ct.IsCancellationRequested)
                {
                    throw kept is null ? new OperationCanceledException(ct) : new ChangesKeptException(kept, ex);
                }
                if (Failure(ex, named, kept, fill.HasWriter) is { } failure)
                {
                    throw failure;
                }
                throw;
            }
        }

        // What the caller gets instead of the exception; null for one that passes as it is: a problem with the file or the request.
        private static TableImportFailedException? Failure(Exception ex, string message, string? kept, bool hasWriter) => ex switch
        {
            TableImportFailedException refused => kept is null ? null : new(refused.Row, refused.Column, refused.Message, refused) { Value = refused.Value, Kept = kept },
            OracleRowRefusedException refused => new(refused.Row, refused.Column, Sentence(message), refused.InnerException) { Kept = kept },
            OracleDatabaseException or OracleGuardedTransaction.NotConfirmedException => new(null, null, "The connection to the server broke during the import.", ex) { Kept = kept },
            TimeoutException => new(null, null, "The server didn't answer in time.", ex) { Kept = kept },
            OracleStatementException => new(null, null, message, ex) { Kept = kept },
            // Before the first row it is a request that can't be done as asked.
            InvalidScriptException when hasWriter => new(null, null, message, ex) { Kept = kept },
            _ => kept is null ? null : new(null, null, message, ex) { Kept = kept }
        };

        private static string Sentence(string text) => text.EndsWith('.') ? text : text + ".";

        // One row's values, or its first problem. The value stays out of the message, which can reach the log.
        private static string?[] Read(List<OracleImportColumn> columns, string?[] values, long row)
        {
            var texts = new string?[columns.Count];
            for (var i = 0; i < texts.Length; i++)
            {
                (texts[i], var problem) = columns[i].Read(values[i]);
                if (problem is null && texts[i] is { } text && OracleImportColumn.HasRegion(columns[i].Edit, text))
                {
                    problem = OracleImportColumn.RegionRefused;
                }
                if (problem is not null)
                {
                    throw new TableImportFailedException(row, columns[i].Edit.Name, problem + ".") { Value = values[i] };
                }
            }
            return texts;
        }

        private void Check(TableImportSpec spec)
        {
            _client.CheckSchema(spec.Schema);
            foreach (var name in spec.Columns.Select(column => column.Name).Prepend(spec.Table))
            {
                try
                {
                    OracleIdentifier.WriteInput(name, "name");
                }
                // A file's header can have any text, and this is no fault of the request.
                catch (ArgumentException ex)
                {
                    throw new InvalidScriptException($"The name {name} isn't one that Oracle can have: a name isn't empty and has no double quote (\").", ex);
                }
            }
        }
    }
}

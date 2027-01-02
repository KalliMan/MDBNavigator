using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Oracle
{
    // Oracle's reading half of a copy to another database type. In a read-only transaction, so the definition and the rows are those of one moment.
    internal sealed class OracleTransferReader : ITableTransferReader
    {
        // A table that was made or changed in the last second or so can't be read in such a transaction (ORA-01466, as in OracleTableCopier).
        private const int JustChanged = 1466;
        private const int JustChangedAttempts = 7;
        private static readonly TimeSpan JustChangedPause = TimeSpan.FromMilliseconds(500);

        private const int NoSuchTable = 942;
        private const int NoSuchColumn = 904;
        // The table, or its rows, went away while the rows were read.
        private const int NoSuchObject = 8103;
        private const int NoPrivilege = 1031;
        // Since 23, for a table that can be written and not read.
        private const int NoSelectPrivilege = 41900;

        // Policies that hide rows or values from a SELECT. Every user may ask for those of the tables it can see.
        private const string PolicyQuery = @"
SELECT COUNT(*) FROM sys.all_policies WHERE object_owner = :owner_name AND object_name = :object_name AND sel = 'YES' AND enable = 'YES'";

        private readonly OracleClient _client;

        internal OracleTransferReader(OracleClient client) => _client = client;

        // As for the copy, only that no row is read: so both say the same.
        public async Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default)
        {
            await using var source = await Open(schema, table, ct);
            return source.Table;
        }

        public async Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default)
        {
            _client.CheckSchema(schema);
            OracleIdentifier.WriteInput(table, nameof(table));
            var transaction = new OracleGuardedTransaction(_client.Connection, _client.Connections, _client.Session);
            try
            {
                return await FromSourceAsync(() => OpenAsync(transaction, schema, table, ct));
            }
            catch
            {
                await EndAsync(_client, transaction);
                throw;
            }
        }

        private async Task<OracleTransferSource> OpenAsync(OracleGuardedTransaction transaction, string schema, string name, CancellationToken ct)
        {
            for (var attempt = 1; ; attempt++)
            {
                await transaction.ChangeAsync("SET TRANSACTION READ ONLY", [], OracleCommands.TimeoutSeconds, ct);
                var table = await OracleCopyCatalog.ReadSourceAsync(transaction, _client.Session, schema, name, withKey: true, withExtras: false, ct);
                var hasPolicy = (await OracleCopyCatalog.ListAsync(transaction, PolicyQuery, schema, name, reader => reader.GetInt32(0), ct)) is [> 0];
                try
                {
                    // No row, but the same answers as the SELECT of the rows: whether the user may, and whether the table is too new.
                    await transaction.QueryAsync(transaction.Command($"SELECT 1 FROM {table.WithSchema} WHERE 1 = 0", []), (_, reader) => reader.Read(), OracleCommands.TimeoutSeconds, ct);
                    return Source(canRead: true);
                }
                catch (OracleStatementException ex) when (ex.Number is NoSuchTable or NoPrivilege or NoSelectPrivilege)
                {
                    return Source(canRead: false);
                }
                catch (OracleStatementException ex) when (ex.Number == JustChanged && attempt < JustChangedAttempts)
                {
                    await transaction.EndAsync();
                    await Task.Delay(JustChangedPause, ct);
                }

                OracleTransferSource Source(bool canRead)
                {
                    var key = table.Key.ToList();
                    int? KeyPosition(OracleCopyColumn column) => key.IndexOf(column.Name) is >= 0 and var at ? at + 1 : null;
                    var columns = table.Columns.Select(column => (Column: column, Read: OracleSourceColumns.Column(column, KeyPosition(column)))).ToList();
                    return new OracleTransferSource(_client, transaction, table.WithSchema, columns.Select(column => column.Read).OfType<OracleSourceColumn>().ToList(), new SharedTable
                    {
                        Schema = schema,
                        Name = name,
                        Columns = columns.Select(column => column.Read?.Shared).OfType<SharedColumn>().ToList(),
                        LeftOut = columns.Where(column => column.Read is null).Select(column => OracleSourceColumns.LeftOut(column.Column, KeyPosition(column.Column) is not null)).ToList(),
                        EstimatedRows = table.Info.Rows is > 0 and var rows ? rows : null,
                        Remarks = OracleSourceColumns.TableRemarks(table, canRead, hasPolicy).ToList()
                    });
                }
            }
        }

        // The text of these errors doesn't say which of the two connections it was. Any other error is the server's own refusal and goes on as it is.
        internal static async Task<T> FromSourceAsync<T>(Func<Task<T>> call)
        {
            try
            {
                return await call();
            }
            catch (OracleDatabaseException ex)
            {
                throw new InvalidScriptException("The connection to the source server broke during the copy.", ex);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException("The source server didn't answer in time.", ex);
            }
            // The definition was read a moment before, and the user could read the table then.
            catch (OracleStatementException ex) when (ex.Number is NoSuchColumn)
            {
                throw new InvalidScriptException($"Someone changed the definition of the source's table during the copy, or one of its columns is computed with something that is gone. The server says: {ex.Message}", ex);
            }
            catch (OracleStatementException ex) when (ex.Number is JustChanged or NoSuchTable or NoSuchObject)
            {
                throw new InvalidScriptException("Someone changed the definition of the source's table during the copy. Try again.", ex);
            }
        }

        internal static async Task EndAsync(OracleClient client, OracleGuardedTransaction transaction)
        {
            await transaction.EndAsync();
            if (transaction.StillBusy is { } busy)
            {
                client.DisposeAfter(busy);
            }
        }
    }
}

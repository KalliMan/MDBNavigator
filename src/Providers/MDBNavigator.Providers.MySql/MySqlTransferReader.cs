using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.MySql
{
    // MySQL's and MariaDB's reading half of a copy to another database type.
    internal sealed class MySqlTransferReader : ITableTransferReader
    {
        private readonly MySqlClient _client;

        public MySqlTransferReader(MySqlClient client) => _client = client;

        // As for the copy, only that no row is read: so both say the same, and a table that is being changed is no half answer.
        public async Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default)
        {
            await using var source = await Open(schema, table, ct);
            return source.Table;
        }

        public async Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default)
        {
            MySqlTableCopier.CheckSchema(_client, schema);
            var session = new MySqlSourceSession(_client);
            try
            {
                await using var stop = new MySqlSourceStop(_client, ct);
                await session.BeginAsync(stop);
                return await MySqlSourceDefinition.ReadAsync(_client, session, stop, table) is { } definition
                    ? new MySqlTransferSource(_client, session, definition)
                    : throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found.");
            }
            catch
            {
                await session.EndAsync();
                throw;
            }
        }
    }
}

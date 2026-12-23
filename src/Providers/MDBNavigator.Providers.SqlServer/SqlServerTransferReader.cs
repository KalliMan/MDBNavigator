using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Microsoft.Data.SqlClient;

namespace MDBNavigator.Providers.SqlServer
{
    // SQL Server's reading half of a copy to another database type. The rows are read in a SNAPSHOT transaction when the database
    // allows it (SqlServerTransferSource). Only SELECTs go to the source, with the locks that every SELECT takes.
    internal sealed class SqlServerTransferReader : ITableTransferReader
    {
        private readonly SqlConnection _connection;
        private readonly Action<Task> _disposeAfter;

        // disposeAfter: SqlServerClient.DisposeAfter.
        public SqlServerTransferReader(SqlConnection connection, Action<Task> disposeAfter)
        {
            _connection = connection;
            _disposeAfter = disposeAfter;
        }

        public async Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default)
            => (await SqlServerSourceDefinition.ReadAsync(new SqlServerSourceConnection(_connection, _disposeAfter), schema, table, ct)).Table;

        public async Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default)
        {
            var connection = new SqlServerSourceConnection(_connection, _disposeAfter);
            var definition = await SqlServerSourceDefinition.ReadAsync(connection, schema, table, ct);
            // Without a column to read the snapshot can't begin, and there will be no rows to read.
            if (!definition.TakesSnapshot || definition.Table.Columns.Count == 0)
            {
                return new SqlServerTransferSource(connection, definition);
            }
            try
            {
                await connection.BeginSnapshotAsync(definition.Table.Schema, definition.Table.Name, definition.Table.Columns[0].Name, ct);
                // Again: the table may have been changed before the snapshot began.
                return new SqlServerTransferSource(connection, await SqlServerSourceDefinition.ReadAsync(connection, schema, table, ct));
            }
            catch
            {
                await connection.EndAsync();
                throw;
            }
        }
    }
}

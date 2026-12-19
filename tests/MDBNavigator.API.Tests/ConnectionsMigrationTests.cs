using MDBNavigator.Connections.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MDBNavigator.API.Tests
{
    // The migration AddConnectionEncryption on a database that already holds saved connections. No container: a temporary
    // SQLite file with a small saved_connections table (the first migration of this context is empty, so the table
    // the accounts context made earlier is all it needs) and one row of each server type.
    public class ConnectionsMigrationTests : IDisposable
    {
        private readonly string _file = Path.Combine(Path.GetTempPath(), $"mdbnav-migration-{Guid.NewGuid():N}.db");

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            File.Delete(_file);
        }

        [Fact]
        public async Task Existing_rows_get_the_encryption_they_always_had()
        {
            var connectionString = $"Data Source={_file}";
            await using (var setup = new SqliteConnection(connectionString))
            {
                await setup.OpenAsync();
                await using var command = setup.CreateCommand();
                command.CommandText = """
                    CREATE TABLE saved_connections (id TEXT PRIMARY KEY, server_type TEXT NOT NULL);
                    INSERT INTO saved_connections VALUES ('pg', 'PostgreSQL'), ('ms', 'MSSQLServer');
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var options = new DbContextOptionsBuilder<ConnectionsDbContext>();
            ConnectionsDbContext.Configure(options, connectionString);
            await using (var context = new ConnectionsDbContext(options.Options))
            {
                await context.Database.MigrateAsync();
            }

            await using var check = new SqliteConnection(connectionString);
            await check.OpenAsync();
            await using var query = check.CreateCommand();
            query.CommandText = "SELECT id, encryption_mode, trust_server_certificate, host_name_in_certificate FROM saved_connections ORDER BY id";
            await using var reader = await query.ExecuteReaderAsync();
            var rows = new List<(string Id, string Mode, long Trust, bool NoName)>();
            while (await reader.ReadAsync())
            {
                rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.IsDBNull(3)));
            }
            Assert.Equal([("ms", "Mandatory", 1L, true), ("pg", "Prefer", 1L, true)], rows);
        }
    }
}

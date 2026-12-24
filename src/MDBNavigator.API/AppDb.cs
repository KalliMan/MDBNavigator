using Microsoft.Data.Sqlite;

namespace MDBNavigator.API
{
    // The app's own SQLite file. The accounts and the connections module both keep their tables in it, so the API
    // resolves its location once and hands it to both.
    public static class AppDb
    {
        public const string ConnectionStringName = "AppDb";
        public const string DefaultConnectionString = "Data Source=data/mdbnavigator.db";

        // Two tables that only this app's database has together, from the accounts and from the connections module: what a file in
        // the folder for SQLite files is recognised by, whatever its name. SqliteOwnDatabaseTests holds them to the real tables.
        public static readonly IReadOnlyCollection<string> TellingTables = ["data_protection_keys", "saved_connections"];

        // A relative file path is taken from the app's folder, not the current directory, so the database is in the
        // same place however the app is started (Visual Studio, dotnet run, a container).
        public static string ResolveConnectionString(IConfiguration configuration, IHostEnvironment environment)
        {
            var builder = new SqliteConnectionStringBuilder(
                configuration.GetConnectionString(ConnectionStringName) ?? DefaultConnectionString);
            if (builder.DataSource != ":memory:" && !Path.IsPathRooted(builder.DataSource))
            {
                builder.DataSource = Path.GetFullPath(Path.Combine(environment.ContentRootPath, builder.DataSource));
            }
            return builder.ToString();
        }

        // The file of a resolved connection string; null for a database in memory.
        public static string? FileOf(string connectionString)
            => new SqliteConnectionStringBuilder(connectionString) is { Mode: not SqliteOpenMode.Memory, DataSource: not (":memory:" or "") } builder
                ? builder.DataSource : null;
    }
}

using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // One file of the folder, opened with its locks (SqliteFileConnection), or none: the connect test and the list of databases need
    // only the folder. The parts share the connection.
    public sealed class SqliteClient : IDatabaseClient
    {
        private readonly SqliteConnection? _connection;

        private SqliteClient(SqliteFolder folder, SqliteWorkPlaces places, string? databaseName, SqliteConnection? connection)
        {
            _connection = connection;
            IsReadOnly = !places.Options.AllowWrites;
            DatabaseName = databaseName;
            DataSource = databaseName ?? ServerTypes.NameOf(ServerType.SQLite);
            var work = databaseName is null ? null : new SqliteWorkReads(places, folder, databaseName);
            Schema = new SqliteSchemaReader(folder, connection, work);
            var scripts = new SqliteScriptGenerator(connection, work);
            Scripts = scripts;
            Conversion = new SqliteObjectConverter(scripts, IsReadOnly);
            Queries = new SqliteQueryRunner(folder, places, databaseName);
            Activity = new SqliteActivityReader();
            TableData = new SqliteTableEditor(folder, places, databaseName);
            TableCopy = new SqliteTableCopier(folder, places, databaseName);
            TableImport = new SqliteTableImporter(folder, places, databaseName);
            TransferReader = new SqliteTransferReader(folder, places, databaseName);
            TransferWriter = new SqliteTransferWriter(folder, places, databaseName);
            TableSets = new SqliteTableSetWriter(folder, places, databaseName, connection);
        }

        // The file's name, for a copy from it. Null without a file.
        internal string? DatabaseName { get; }
        // The file's name only: this goes to the browser, and the folder's path is the administrator's to know.
        public string DataSource { get; }
        public ServerType ServerType => ServerType.SQLite;
        // As "MySQL 8.4": the version decides what the SQL may use.
        public string ProductName { get; } = $"SQLite {string.Join('.', raw.sqlite3_libversion().utf8_to_string().Split('.').Take(2))}";
        // Whether Sqlite:AllowWrites is off. The assistant's prompt says so.
        public bool IsReadOnly { get; }
        public ISchemaReader Schema { get; }
        public IScriptGenerator Scripts { get; }
        public IQueryRunner Queries { get; }
        public IActivityReader Activity { get; }
        public ITableEditor TableData { get; }
        public ITableCopier TableCopy { get; }
        public ITableImporter TableImport { get; }
        public ITableTransferReader TransferReader { get; }
        public ITableTransferWriter TransferWriter { get; }
        public ITableSetWriter TableSets { get; }
        public IObjectConverter Conversion { get; }

        internal static SqliteClient Open(SqliteFolder folder, SqliteWorkPlaces places, string? databaseName)
        {
            if (string.IsNullOrEmpty(databaseName))
            {
                folder.EnsureReadable();
                return new SqliteClient(folder, places, null, null);
            }

            return new SqliteClient(folder, places, databaseName, folder.Open(databaseName));
        }

        public ValueTask DisposeAsync() => _connection?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}

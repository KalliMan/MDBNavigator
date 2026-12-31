namespace MDBNavigator.Providers.Abstractions
{
    // One open connection to one database. Disposing it closes the connection.
    public interface IDatabaseClient : IAsyncDisposable
    {
        string DataSource { get; }
        // The server type this client talks to, for what outside the provider depends on it (the assistant's prompt).
        ServerType ServerType { get; }
        // The server's product as its users name it, for the same: "MySQL 8.4", "MariaDB 11.8". MySQL's provider serves both and
        // adds the version, because what their SQL accepts differs by both. PostgreSQL's and SQL Server's give the names their
        // assistant prompts have always used, "PostgreSQL" and "Microsoft SQL Server"; those prompts don't read it.
        string ProductName { get; }
        // What this version of the server doesn't have, in a sentence for the AI assistant. Null: nothing to say (every type but Oracle).
        string? VersionNotes => null;
        // The database that a connection without a choice opened, where that isn't the settings' DatabaseName. Only Oracle, whose
        // DatabaseName is a service: the user's own schema. Null elsewhere.
        string? OpenDatabaseName => null;
        // Whether nothing can be changed through this connection, whoever the user is; also for the prompt. Only SQLite and MongoDB say so: a
        // server decides by the user's rights.
        bool IsReadOnly => false;
        // Null where the server reads the user's text itself, as every SQL database does.
        ICommandLanguage? Language => null;
        ISchemaReader Schema { get; }
        IScriptGenerator Scripts { get; }
        IQueryRunner Queries { get; }
        IActivityReader Activity { get; }
        ITableEditor TableData { get; }
        ITableCopier TableCopy { get; }
        ITableImporter TableImport { get; }
        // The two halves of a copy between database types. Not to be mixed up with TableCopy, which copies within one type.
        ITableTransferReader TransferReader { get; }
        ITableTransferWriter TransferWriter { get; }
        // For a copy into several existing tables: their foreign keys, and deleting their rows.
        ITableSetWriter TableSets { get; }
        // Reading definitions and writing new objects for Convert to…
        IObjectConverter Conversion { get; }
    }
}

namespace MDBNavigator.Providers.Abstractions
{
    // One open connection to one database. Disposing it closes the connection.
    public interface IDatabaseClient : IAsyncDisposable
    {
        string DataSource { get; }
        // The server type this client talks to, for what outside the provider depends on it (the assistant's prompt).
        ServerType ServerType { get; }
        ISchemaReader Schema { get; }
        IScriptGenerator Scripts { get; }
        IQueryRunner Queries { get; }
        IActivityReader Activity { get; }
        ITableEditor TableData { get; }
        ITableCopier TableCopy { get; }
        ITableImporter TableImport { get; }
    }
}

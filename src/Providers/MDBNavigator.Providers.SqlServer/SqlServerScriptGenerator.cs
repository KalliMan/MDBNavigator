using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.SqlServer
{
    // Scripts from the tree come in 2.8f (DatabaseFeature.Scripts). Until then SqlServerProvider doesn't declare the
    // feature, the UI doesn't offer it, and a hand-made request is refused here (400), before anything reaches the server.
    internal sealed class SqlServerScriptGenerator : IScriptGenerator
    {
        public string GetTopNTableRecordsScript(string schema, string table, int? recordsNumber)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public string GetCreateNewTableScript(string schema)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public Task<string> GetCreateTableScript(string schema, string table, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public string GetDropTableScript(string schema, string table)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public Task<string> GetInsertTableScript(string schema, string table, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public string GetCreateStoredProcedureScript(string schema)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public string GetCreateFunctionScript(string schema)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public Task<string> GetProcedureDefinition(string schema, string name, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public Task<string> GetDropProcedureScript(string schema, string name, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public Task<string> GetViewDefinition(string schema, string name, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public string GetCreateViewScript(string schema)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);

        public string GetDropViewScript(string schema, string name)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Scripts);
    }
}

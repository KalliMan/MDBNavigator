using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.Oracle
{
    // Until 2.21e.
    internal sealed class OracleScriptGenerator : IScriptGenerator
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.Oracle, DatabaseFeature.Scripts);

        public string GetTopNTableRecordsScript(string schema, string table, int? recordsNumber) => throw NotAvailable();
        public string GetCreateNewTableScript(string schema) => throw NotAvailable();
        public Task<string> GetCreateTableScript(string schema, string table, CancellationToken ct = default) => throw NotAvailable();
        public string GetDropTableScript(string schema, string table) => throw NotAvailable();
        public Task<string> GetInsertTableScript(string schema, string table, CancellationToken ct = default) => throw NotAvailable();

        public string GetCreateStoredProcedureScript(string schema) => throw NotAvailable();
        public string GetCreateFunctionScript(string schema) => throw NotAvailable();
        public Task<string> GetProcedureDefinition(string schema, string name, CancellationToken ct = default) => throw NotAvailable();
        public Task<string> GetDropProcedureScript(string schema, string name, CancellationToken ct = default) => throw NotAvailable();

        public Task<string> GetViewDefinition(string schema, string name, CancellationToken ct = default) => throw NotAvailable();
        public string GetCreateViewScript(string schema) => throw NotAvailable();
        public string GetDropViewScript(string schema, string name) => throw NotAvailable();
    }
}

using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.Oracle
{
    // Until 2.21j.
    internal sealed class OracleTableEditor : ITableEditor
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.Oracle, DatabaseFeature.EditData);

        public Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default) => throw NotAvailable();
        public Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default) => throw NotAvailable();
        public Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default) => throw NotAvailable();
    }
}

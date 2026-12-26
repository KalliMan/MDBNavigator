using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.MongoDb
{
    // Editing documents in a grid is on the list for later (spec, "Later").
    internal sealed class MongoTableEditor : ITableEditor
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.MongoDB, DatabaseFeature.EditData);

        public Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default)
            => throw NotAvailable();
        public Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
            => throw NotAvailable();
        public Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
            => throw NotAvailable();
    }
}

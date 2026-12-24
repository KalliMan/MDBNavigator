using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.Sqlite
{
    // Refuses everything until the step that edits data (2.13i).
    internal sealed class SqliteTableEditor : ITableEditor
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.SQLite, DatabaseFeature.EditData);

        public Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default)
            => throw NotAvailable();
        public Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
            => throw NotAvailable();
        public Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
            => throw NotAvailable();
    }
}

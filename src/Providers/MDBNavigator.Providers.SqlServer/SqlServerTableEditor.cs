using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.SqlServer
{
    // Edit Data comes in 2.8k (DatabaseFeature.EditData). Until then SqlServerProvider doesn't declare the feature, the UI
    // doesn't offer it, and a hand-made request is refused here (400), before anything reaches the server.
    internal sealed class SqlServerTableEditor : ITableEditor
    {
        public Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.EditData);

        public Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.EditData);

        public Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.EditData);
    }
}

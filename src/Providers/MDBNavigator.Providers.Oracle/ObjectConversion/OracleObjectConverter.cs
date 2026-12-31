using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.Oracle
{
    // Until 2.21l.
    internal sealed class OracleObjectConverter : IObjectConverter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.Oracle, DatabaseFeature.CopyFromOtherTypes);

        public Task<ObjectSource> ReadSource(ObjectKind kind, string schema, string name, CancellationToken ct = default) => throw NotAvailable();
        public Task<ObjectTarget> ReadTarget(ObjectKind kind, string schema, string name, CancellationToken ct = default) => throw NotAvailable();
    }
}

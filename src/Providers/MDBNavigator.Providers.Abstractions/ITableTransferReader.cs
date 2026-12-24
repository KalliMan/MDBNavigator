using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Abstractions
{
    // The reading half of a copy to another database type (DatabaseFeature.CopyToOtherTypes): describes a table in shared types and
    // gives its rows as shared values. It knows nothing of the target.
    // Both throw DatabaseObjectNotFoundException when there is no ordinary or partitioned table of that name.
    public interface ITableTransferReader
    {
        // For the review: reads the catalog only, no rows. On SQLite also rows, for two seconds: its types promise nothing about the values.
        Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default);

        // For the copy: begins the one consistent picture that the server can give, and describes the table inside it. Until the
        // source is disposed, the client can't be used for anything else.
        Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default);
    }
}

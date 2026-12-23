using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // A copy between two database types: joins the reading half of the source's provider to the writing half of the target's. Neither
    // knows the other. Within one type ITableCopier copies, which keeps more (docs/specs/copy-across-types.md, decision 10).
    public static class TableCopyAcrossTypes
    {
        // Reads both catalogs and writes nothing.
        public static async Task<TransferReview> ReviewAsync(IDatabaseClient source, IDatabaseClient target, TableCopySpec spec, CancellationToken ct)
        {
            try
            {
                var table = await source.TransferReader.Describe(spec.SourceSchema, spec.SourceTable, ct);
                return await target.TransferWriter.Review(table, spec, ct);
            }
            catch (FeatureNotAvailableException ex)
            {
                throw NotSupported(source, target, ex);
            }
        }

        // Takes no review: Write works it out again from the table as it is inside the source's snapshot.
        public static async Task<TableCopyResult> CopyAsync(IDatabaseClient source, IDatabaseClient target, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct)
        {
            try
            {
                // Disposed before the two clients, which are the caller's.
                await using var table = await source.TransferReader.Open(spec.SourceSchema, spec.SourceTable, ct);
                return await target.TransferWriter.Write(table, spec, onStarted, onProgress, ct);
            }
            catch (FeatureNotAvailableException ex)
            {
                throw NotSupported(source, target, ex);
            }
        }

        // The half's own message names only its server type ("Not available for MySQL."), and here two are in question.
        private static InvalidScriptException NotSupported(IDatabaseClient source, IDatabaseClient target, FeatureNotAvailableException half)
            => new($"Copying a table from {ServerTypes.NameOf(source.ServerType)} to {ServerTypes.NameOf(target.ServerType)} is not supported yet.", half);
    }
}

using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.Abstractions
{
    // Copies a table from another database (the source client) into this client's database, in one transaction here:
    // when it fails or is cancelled, nothing is written. The source is read in one read-only snapshot.
    // Throws DatabaseObjectNotFoundException when the source table, or in append mode the target table, is not an
    // ordinary or partitioned table. Throws InvalidScriptException (message for the user) when the copy can't be done as
    // asked: the source is another database type, the target table exists (create), no column names in common (append),
    // a target name too long. A DbException is the database's own refusal (a type that doesn't exist, a value the
    // target column can't take, permissions).
    public interface ITableCopier
    {
        // onStarted: once, before the first row. onProgress: the rows copied so far, after each chunk read (often; the
        // caller decides how often to pass it on). Both are awaited.
        Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default);
    }
}

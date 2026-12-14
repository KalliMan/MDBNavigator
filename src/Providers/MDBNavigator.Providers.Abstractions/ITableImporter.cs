using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.Abstractions
{
    // Writes rows from a file into a table. Every value travels as text and is converted by the database.
    // Both methods check the target first and throw:
    //   InvalidScriptException (message for the user): a name longer than 63 bytes; Create: the schema does not exist,
    //   or a relation of that name exists; Append: a column the table doesn't have, or a generated column.
    //   DatabaseObjectNotFoundException: Append, and the table is not an ordinary or partitioned table.
    public interface ITableImporter
    {
        // The statements Import would run, with these rows as INSERT ... VALUES literals. moreRows: the file has rows
        // after these (the script says so in a comment). Runs nothing but catalog reads.
        Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default);

        // In one transaction: Create makes the table; the rows go in with COPY; Append moves identity sequences. Returns
        // the rows written. Each row has one value per spec column, null for NULL. An exception from the rows (a bad
        // file) cancels the COPY, rolls back and is rethrown as it is. A DbException during the COPY or the commit is
        // rethrown as TableImportFailedException, after rolling back.
        Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default);
    }
}

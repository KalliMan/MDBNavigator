using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.Abstractions
{
    // Writes rows from a file into a table. Every value travels as text and is converted by the database.
    // Both methods check the target first and throw:
    //   InvalidScriptException (message for the user): a name or a number of columns over the server's limit; Create: the
    //   schema does not exist, or something of that name exists; Append: a column the table doesn't have, or one that
    //   can't be written.
    //   DatabaseObjectNotFoundException: Append, and the table is not an ordinary or partitioned table.
    public interface ITableImporter
    {
        // The statements Import would run, with these rows as INSERT ... VALUES literals. moreRows: the file has rows
        // after these (the script says so in a comment). Writes nothing to the database. Throws TableImportFailedException
        // for a row that Import would refuse, when the provider can tell.
        Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default);

        // All or nothing: Create makes the table, then the rows go in, and the next identity value moves past them. Returns
        // the rows written. Each row has one value per spec column, null for NULL. An exception from the rows (a bad file)
        // is rethrown as it is, with nothing written. A DbException is rethrown as TableImportFailedException, after rolling
        // back. ChangesKeptException: it isn't known whether the rows are there.
        Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default);
    }
}

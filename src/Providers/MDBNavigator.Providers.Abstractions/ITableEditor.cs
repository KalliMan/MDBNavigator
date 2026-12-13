using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Providers.Abstractions
{
    // Reads a table's rows for editing and writes changes back. Every value travels as text and is converted by the
    // database, so nothing is lost on the way through the browser.
    // Throws DatabaseObjectNotFoundException when the schema.table is not an ordinary or partitioned table.
    // Throws InvalidScriptException (message for the user) for a request that can't be done as asked: a filter of more
    // than one statement, a change to a table without a primary key, an unknown or read-only column, a key with the
    // wrong number of values.
    public interface ITableEditor
    {
        Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default);

        // The statements Apply would run, as one script with literal values, in Apply's order.
        Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default);

        // All changes in one transaction; returns the rows touched. Throws TableChangeFailedException (after rolling
        // back) when a change fails or an update/delete does not touch exactly one row.
        Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default);
    }
}

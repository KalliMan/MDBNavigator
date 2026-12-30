using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.Abstractions
{
    // What a copy into several existing tables needs of its target besides each table's own copy.
    public interface ITableSetWriter
    {
        // The foreign keys that begin or end at one of these tables, from every schema that the user may see. Reads the catalog only.
        Task<TableSetKeys> ReadKeys(string schema, IReadOnlyList<string> tables, CancellationToken ct = default);

        // Deletes all rows of these tables, in this order, in one transaction: all of them or nothing. Throws InvalidScriptException when
        // a table still has rows afterwards (a trigger kept them) or can't undo a deletion, DatabaseObjectNotFoundException for a
        // missing table, ChangesKeptException when it isn't known whether the rows are gone.
        Task Empty(string schema, IReadOnlyList<string> tables, CancellationToken ct = default);
    }
}

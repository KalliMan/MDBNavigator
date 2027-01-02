using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Providers.Abstractions
{
    // What the tree shows. Async members take the request's CancellationToken, so an abandoned request stops its database call.
    public interface ISchemaReader
    {
        Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default);

        Task<IEnumerable<DbTable>> GetTables(CancellationToken ct = default);
        Task<TableDefinition> GetTableDefinition(string schema, string table, CancellationToken ct = default);
        Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default);

        Task<IEnumerable<DbProcedure>> GetStoredProcedures(CancellationToken ct = default);
        Task<IEnumerable<DbProcedure>> GetFunctions(CancellationToken ct = default);

        // Only Oracle has them.
        Task<IEnumerable<DbPackage>> GetPackages(CancellationToken ct = default) => Task.FromResult<IEnumerable<DbPackage>>([]);

        Task<IEnumerable<DbView>> GetViews(CancellationToken ct = default);

        // Every table, view, column and function name of the database in one answer, for the editor's completion.
        Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default);

        // The keys of every index that a query can use, of the tables with these names in any schema; ordered by table, then index (primary key
        // first), then the key's place. Names that don't exist are left out.
        Task<IReadOnlyList<IndexKey>> GetIndexKeys(IReadOnlyList<string> tables, CancellationToken ct = default);
    }
}

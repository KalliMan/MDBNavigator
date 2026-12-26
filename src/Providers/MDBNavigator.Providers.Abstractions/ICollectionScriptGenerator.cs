namespace MDBNavigator.Providers.Abstractions
{
    // The scripts that only a server with collections has (MongoDB, FerretDB). Its tables are collections: the other scripts of the tree
    // come from IScriptGenerator, as everywhere. A generator that doesn't have this interface answers that its server has none of these.
    public interface ICollectionScriptGenerator : IScriptGenerator
    {
        string GetCountDocumentsScript(string schema, string collection);
        string GetRenameCollectionScript(string schema, string collection);

        string GetCreateNewIndexScript(string schema, string collection);
        // index: the name in the tree.
        Task<string> GetIndexDefinition(string schema, string collection, string index, CancellationToken ct = default);
        string GetDropIndexScript(string schema, string collection, string index);
    }
}

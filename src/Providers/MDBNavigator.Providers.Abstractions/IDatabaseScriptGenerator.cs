namespace MDBNavigator.Providers.Abstractions
{
    // Scripts about whole databases. Only where a database can be made with a statement: a SQLite database is a file, and MongoDB makes one
    // with its first document. A generator that doesn't have this interface answers that its server has none of these.
    public interface IDatabaseScriptGenerator : IScriptGenerator
    {
        string GetCreateDatabaseScript();
        string GetDropDatabaseScript(string name);
        Task<string> GetRenameDatabaseScript(string name, CancellationToken ct = default);
    }
}

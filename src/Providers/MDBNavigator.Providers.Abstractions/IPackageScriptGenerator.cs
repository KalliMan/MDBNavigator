namespace MDBNavigator.Providers.Abstractions
{
    // The scripts that only a server with packages has (Oracle). A generator that doesn't have this interface answers that its server has
    // none of these, as for ICollectionScriptGenerator.
    public interface IPackageScriptGenerator : IScriptGenerator
    {
        string GetCreatePackageScript(string schema);
        // The specification and, when there is one that the user may see, the body.
        Task<string> GetPackageDefinition(string schema, string name, CancellationToken ct = default);
        string GetDropPackageScript(string schema, string name);
    }
}

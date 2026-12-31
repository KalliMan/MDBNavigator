using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Workbench.Application.Scripts
{
    public class GetScriptHandler : ConnectionRequestHandler<GetScriptQuery, string>
    {
        public GetScriptHandler(IDatabaseConnector connector) : base(connector) { }

        protected override Task<string> Handle(GetScriptQuery request, IDatabaseClient database, CancellationToken cancellationToken)
        {
            var scripts = database.Scripts;
            var schema = request.Schema;

            // Each arm reads the name only if its kind needs one, so the kinds without an object name never ask for it.
            return request.Kind switch
            {
                ScriptKind.TopNTableRecords => Task.FromResult(scripts.GetTopNTableRecordsScript(schema, NameOf(request), request.RecordsNumber)),
                ScriptKind.CreateNewTable => Task.FromResult(scripts.GetCreateNewTableScript(schema)),
                ScriptKind.CreateTable => scripts.GetCreateTableScript(schema, NameOf(request), cancellationToken),
                ScriptKind.DropTable => Task.FromResult(scripts.GetDropTableScript(schema, NameOf(request))),
                ScriptKind.InsertTable => scripts.GetInsertTableScript(schema, NameOf(request), cancellationToken),
                ScriptKind.CreateStoredProcedure => Task.FromResult(scripts.GetCreateStoredProcedureScript(schema)),
                ScriptKind.CreateFunction => Task.FromResult(scripts.GetCreateFunctionScript(schema)),
                ScriptKind.ProcedureDefinition => scripts.GetProcedureDefinition(schema, NameOf(request), cancellationToken),
                ScriptKind.DropProcedure => scripts.GetDropProcedureScript(schema, NameOf(request), cancellationToken),
                ScriptKind.ViewDefinition => scripts.GetViewDefinition(schema, NameOf(request), cancellationToken),
                ScriptKind.CreateView => Task.FromResult(scripts.GetCreateViewScript(schema)),
                ScriptKind.DropView => scripts.GetDropViewScript(schema, NameOf(request), cancellationToken),
                ScriptKind.CreatePackage => Task.FromResult(PackageScripts(database).GetCreatePackageScript(schema)),
                ScriptKind.PackageDefinition => PackageScripts(database).GetPackageDefinition(schema, NameOf(request), cancellationToken),
                ScriptKind.DropPackage => Task.FromResult(PackageScripts(database).GetDropPackageScript(schema, NameOf(request))),
                ScriptKind.CountDocuments => Task.FromResult(CollectionScripts(database).GetCountDocumentsScript(schema, NameOf(request))),
                ScriptKind.RenameTable => Task.FromResult(CollectionScripts(database).GetRenameCollectionScript(schema, NameOf(request))),
                ScriptKind.CreateNewIndex => Task.FromResult(CollectionScripts(database).GetCreateNewIndexScript(schema, NameOf(request))),
                ScriptKind.IndexDefinition => CollectionScripts(database).GetIndexDefinition(schema, NameOf(request), IndexOf(request), cancellationToken),
                ScriptKind.DropIndex => Task.FromResult(CollectionScripts(database).GetDropIndexScript(schema, NameOf(request), IndexOf(request))),
                ScriptKind.CreateDatabase => Task.FromResult(DatabaseScripts(database).GetCreateDatabaseScript()),
                ScriptKind.DropDatabase => Task.FromResult(DatabaseScripts(database).GetDropDatabaseScript(NameOf(request))),
                ScriptKind.RenameDatabase => DatabaseScripts(database).GetRenameDatabaseScript(NameOf(request), cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(request), request.Kind, "Unknown script kind.")
            };
        }

        // Only Oracle has these.
        private static IPackageScriptGenerator PackageScripts(IDatabaseClient database)
            => database.Scripts as IPackageScriptGenerator ?? throw new FeatureNotAvailableException(database.ServerType, DatabaseFeature.Scripts);

        // The SQL types have none of these scripts.
        private static ICollectionScriptGenerator CollectionScripts(IDatabaseClient database)
            => database.Scripts as ICollectionScriptGenerator ?? throw new FeatureNotAvailableException(database.ServerType, DatabaseFeature.Scripts);

        // SQLite and MongoDB have none of these.
        private static IDatabaseScriptGenerator DatabaseScripts(IDatabaseClient database)
            => database.Scripts as IDatabaseScriptGenerator ?? throw new FeatureNotAvailableException(database.ServerType, DatabaseFeature.DatabaseScripts);

        // The controller always sends the name; a request without one is a caller's mistake (400 through the middleware).
        private static string NameOf(GetScriptQuery request)
            => request.Name ?? throw new ArgumentException("Name is required for this script.", nameof(request));

        private static string IndexOf(GetScriptQuery request)
            => request.Index ?? throw new ArgumentException("The name of the index is required for this script.", nameof(request));
    }
}

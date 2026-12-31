namespace MDBNavigator.Workbench.Application.Scripts
{
    // The scripts the tree's context menu offers. One value per route of DatabaseCommandController.
    public enum ScriptKind
    {
        TopNTableRecords,
        CreateNewTable,
        CreateTable,
        DropTable,
        InsertTable,
        CreateStoredProcedure,
        CreateFunction,
        ProcedureDefinition,
        DropProcedure,
        ViewDefinition,
        CreateView,
        DropView,
        // Only where there are packages (IPackageScriptGenerator).
        CreatePackage,
        PackageDefinition,
        DropPackage,
        // Only where the tables are collections (ICollectionScriptGenerator).
        CountDocuments,
        RenameTable,
        CreateNewIndex,
        IndexDefinition,
        DropIndex,
        // Only where a database is made with a statement (IDatabaseScriptGenerator).
        CreateDatabase,
        DropDatabase,
        RenameDatabase
    }
}

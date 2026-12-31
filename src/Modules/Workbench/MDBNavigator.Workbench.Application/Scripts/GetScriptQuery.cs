using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Scripts
{
    // Name: the table, view or routine, for the kinds that are about an existing object. RecordsNumber: TopNTableRecords only.
    // Index: IndexDefinition and DropIndex only, whose Name is the table.
    // The database kinds have no Schema (""): Name is the database the script is about, DatabaseName the one that is opened.
    public record GetScriptQuery(string SessionId, string ConnectionId, string DatabaseName, ScriptKind Kind, string Schema,
        string? Name = null, int? RecordsNumber = null, string? Index = null) : IQuery<string>, IConnectionRequest;
}

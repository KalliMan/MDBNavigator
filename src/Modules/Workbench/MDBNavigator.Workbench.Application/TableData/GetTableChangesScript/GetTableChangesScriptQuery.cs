using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.TableData.GetTableChangesScript
{
    // The statements the changes would run, written with literal values for the user to review. Nothing is run. The
    // values are the user's data: they must not be logged.
    public record GetTableChangesScriptQuery(string SessionId, string ConnectionId, string DatabaseName, string Schema, string Table,
        IReadOnlyList<TableChangeInput> Changes) : IQuery<TableChangesScriptDto>, IConnectionRequest;

    public class GetTableChangesScriptHandler : ConnectionRequestHandler<GetTableChangesScriptQuery, TableChangesScriptDto>
    {
        public GetTableChangesScriptHandler(IDatabaseConnector connector) : base(connector) { }

        protected override async Task<TableChangesScriptDto> Handle(GetTableChangesScriptQuery request, IDatabaseClient database, CancellationToken cancellationToken)
        {
            var script = await database.TableData.BuildScript(request.Schema, request.Table, request.Changes.ToChanges(), cancellationToken);
            return new TableChangesScriptDto { Script = script };
        }
    }
}

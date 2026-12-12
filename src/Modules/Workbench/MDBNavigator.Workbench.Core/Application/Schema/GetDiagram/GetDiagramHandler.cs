using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Workbench.Application.Schema.GetDiagram
{
    public class GetDiagramHandler : ConnectionRequestHandler<GetDiagramQuery, DatabaseDiagramDto>
    {
        public GetDiagramHandler(IDatabaseConnector connector) : base(connector) { }

        protected override async Task<DatabaseDiagramDto> Handle(GetDiagramQuery request, IDatabaseClient database, CancellationToken cancellationToken)
        {
            var diagram = await database.Schema.GetDiagram(cancellationToken);
            return new DatabaseDiagramDto
            {
                ConnectionId = request.ConnectionId,
                DataSource = database.DataSource,
                DatabaseName = request.DatabaseName,
                Tables = diagram.Tables,
                ForeignKeys = diagram.ForeignKeys,
                Truncated = diagram.Truncated
            };
        }
    }
}

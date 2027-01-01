using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Activity.GetTableSizes
{
    public record GetTableSizesQuery(string SessionId, string ConnectionId, string DatabaseName) : IQuery<TableSizesDto>, IConnectionRequest;

    public class GetTableSizesHandler : ConnectionRequestHandler<GetTableSizesQuery, TableSizesDto>
    {
        public GetTableSizesHandler(IDatabaseConnector connector) : base(connector) { }

        protected override async Task<TableSizesDto> Handle(GetTableSizesQuery request, IDatabaseClient database, CancellationToken cancellationToken)
        {
            var sizes = await database.Activity.GetTableSizes(cancellationToken);
            return new TableSizesDto
            {
                ConnectionId = request.ConnectionId,
                DataSource = database.DataSource,
                DatabaseName = request.DatabaseName,
                Tables = sizes.Tables,
                LockedTables = sizes.LockedTables,
                IsEstimate = sizes.IsEstimate,
                UnknownTables = sizes.UnknownTables
            };
        }
    }
}

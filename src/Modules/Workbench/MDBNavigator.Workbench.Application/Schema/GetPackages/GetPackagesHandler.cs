using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Schema.GetPackages
{
    public record GetPackagesQuery(string SessionId, string ConnectionId, string DatabaseName) : IQuery<PackagesDetailsDto>, IConnectionRequest;

    public class GetPackagesHandler : ConnectionRequestHandler<GetPackagesQuery, PackagesDetailsDto>
    {
        public GetPackagesHandler(IDatabaseConnector connector) : base(connector) { }

        protected override async Task<PackagesDetailsDto> Handle(GetPackagesQuery request, IDatabaseClient database, CancellationToken cancellationToken)
        {
            var items = await database.Schema.GetPackages(cancellationToken);
            return new PackagesDetailsDto
            {
                ConnectionId = request.ConnectionId,
                DataSource = database.DataSource,
                DatabaseName = request.DatabaseName,
                Packages = items
            };
        }
    }
}

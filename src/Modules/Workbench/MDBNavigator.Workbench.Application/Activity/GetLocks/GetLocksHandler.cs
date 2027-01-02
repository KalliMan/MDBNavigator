using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Activity.GetLocks
{
    public record GetLocksQuery(string SessionId, string ConnectionId) : IQuery<LocksDto>, IConnectionRequest
    {
        public string? DatabaseName => null;
    }

    public class GetLocksHandler : ConnectionRequestHandler<GetLocksQuery, LocksDto>
    {
        public GetLocksHandler(IDatabaseConnector connector) : base(connector) { }

        protected override async Task<LocksDto> Handle(GetLocksQuery request, IDatabaseClient database, CancellationToken cancellationToken)
        {
            var locks = await database.Activity.GetLocks(cancellationToken);
            return new LocksDto
            {
                ConnectionId = request.ConnectionId,
                DataSource = database.DataSource,
                Locks = locks.Locks,
                OnlyWaitedFor = locks.OnlyWaitedFor,
                Instance = locks.Instance
            };
        }
    }
}

using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.TableData.ApplyTableChanges
{
    public class ApplyTableChangesCommandHandler : ICommandHandler<ApplyTableChangesCommand, ApplyTableChangesResultDto>
    {
        private readonly IDatabaseConnector _connector;
        private readonly IDatabaseErrorDescriber _errorDescriber;

        public ApplyTableChangesCommandHandler(IDatabaseConnector connector, IDatabaseErrorDescriber errorDescriber)
        {
            _connector = connector;
            _errorDescriber = errorDescriber;
        }

        public async Task<ApplyTableChangesResultDto> Handle(ApplyTableChangesCommand request, CancellationToken cancellationToken)
        {
            await using var database = await _connector.OpenAsync(request.SessionId, request.ConnectionId, request.DatabaseName, cancellationToken);
            try
            {
                var affected = await database.TableData.Apply(request.Schema, request.Table, request.Changes.ToChanges(), cancellationToken);
                return new ApplyTableChangesResultDto { Applied = true, RowsAffected = affected };
            }
            catch (TableChangeFailedException ex)
            {
                // A change that failed is an answer for the tab to show at the row, not an HTTP error. The describer adds
                // the server's detail and hint to a database error, as it does for a query.
                return new ApplyTableChangesResultDto
                {
                    Applied = false,
                    RowsAffected = 0,
                    FailedChange = ex.ChangeIndex,
                    Error = ex.InnerException is null ? ex.Message : _errorDescriber.Describe(ex.InnerException),
                    MayBeSaved = ex.MayBeSaved
                };
            }
        }
    }
}

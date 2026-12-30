using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.TableCopy.CheckTableReplace
{
    // Whether the foreign keys of the target allow the rows of these tables to be replaced, asked before the user is asked. Reads the
    // target's catalog only. The copy doesn't take the answer back: it checks again.
    public record CheckTableReplaceQuery(string SessionId, string SourceConnectionId, string SourceDatabase, string SourceSchema,
        string TargetConnectionId, string TargetDatabase, string TargetSchema, IReadOnlyList<string> Tables) : IQuery<TableReplaceCheckDto>;

    public class TableReplaceCheckDto
    {
        // Null: nothing speaks against it.
        public string? Refusal { get; init; }
    }

    public class CheckTableReplaceHandler : IQueryHandler<CheckTableReplaceQuery, TableReplaceCheckDto>
    {
        private readonly IDatabaseConnector _connector;
        private readonly IDatabaseErrorDescriber? _errorDescriber;

        public CheckTableReplaceHandler(IDatabaseConnector connector, IDatabaseErrorDescriber? errorDescriber = null)
        {
            _connector = connector;
            _errorDescriber = errorDescriber;
        }

        public async Task<TableReplaceCheckDto> Handle(CheckTableReplaceQuery request, CancellationToken cancellationToken)
        {
            // An error here is the request's, as in the review.
            await using var target = await _connector.OpenAsync(request.SessionId, request.TargetConnectionId, request.TargetDatabase, cancellationToken);

            try
            {
                var keys = await target.TableSets.ReadKeys(request.TargetSchema, request.Tables, cancellationToken);
                return new TableReplaceCheckDto { Refusal = ReplaceRefusal.Of(TableCopyOrder.Of(request.TargetSchema, request.Tables, keys)) };
            }
            catch (Exception ex) when (TableCopyRunner.IsExpected(ex) && !cancellationToken.IsCancellationRequested)
            {
                // Such as a SQLite file whose keys can't be read: the copy would be refused too.
                return new TableReplaceCheckDto { Refusal = _errorDescriber?.Describe(ex) ?? ex.Message };
            }
        }
    }
}

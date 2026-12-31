using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Workbench.Application.Schema.GetCompletionSchema
{
    public class GetCompletionSchemaHandler : ConnectionRequestHandler<GetCompletionSchemaQuery, CompletionSchemaDto>
    {
        public GetCompletionSchemaHandler(IDatabaseConnector connector) : base(connector) { }

        protected override async Task<CompletionSchemaDto> Handle(GetCompletionSchemaQuery request, IDatabaseClient database, CancellationToken cancellationToken)
        {
            var schema = await database.Schema.GetCompletionSchema(cancellationToken);
            return new CompletionSchemaDto
            {
                ConnectionId = request.ConnectionId,
                DataSource = database.DataSource,
                DatabaseName = request.DatabaseName,
                SearchPath = schema.SearchPath,
                Schemas = schema.Schemas,
                Relations = schema.Relations,
                Functions = schema.Functions,
                CaseSensitive = schema.CaseSensitive,
                Truncated = schema.Truncated,
                ColumnsMissingForNow = schema.ColumnsMissingForNow,
                NamesInQuotes = schema.NamesInQuotes
            };
        }
    }
}

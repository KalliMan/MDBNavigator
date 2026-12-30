using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.Workbench.Application.ObjectConversion.CheckConversion
{
    // Before Convert: what the target holds under the name, and whether the definition is so long that the answer may be cut off.
    public record CheckConversionQuery(string SessionId, string SourceConnectionId, string SourceDatabase, string SourceSchema, string SourceName,
        ObjectKind Kind, string TargetConnectionId, string TargetDatabase, string TargetSchema, string TargetName) : IQuery<ConversionCheckDto>;

    public class CheckConversionQueryHandler : IQueryHandler<CheckConversionQuery, ConversionCheckDto>
    {
        private readonly IDatabaseConnector _connector;
        private readonly IAssistantClient _client;
        private readonly AssistantOptions _options;

        public CheckConversionQueryHandler(IDatabaseConnector connector, IAssistantClient client, AssistantOptions options)
        {
            _connector = connector;
            _client = client;
            _options = options;
        }

        public async Task<ConversionCheckDto> Handle(CheckConversionQuery request, CancellationToken cancellationToken)
        {
            if (!_client.IsEnabled)
            {
                throw new ObjectNotFoundException("The AI assistant is not set up on this server.");
            }

            await using var source = await _connector.OpenAsync(request.SessionId, request.SourceConnectionId, request.SourceDatabase, cancellationToken);
            await using var target = await _connector.OpenAsync(request.SessionId, request.TargetConnectionId, request.TargetDatabase, cancellationToken);
            // A definition that can't be read is for the report of convert.
            var definition = (await source.Conversion.ReadSource(request.Kind, request.SourceSchema, request.SourceName, cancellationToken)).Text;
            var found = await target.Conversion.ReadTarget(request.Kind, request.TargetSchema, request.TargetName, cancellationToken);

            return new ConversionCheckDto
            {
                Problem = found.Problem,
                ExistingKind = found.Existing?.Kind,
                WhyNotReplace = found.Existing?.WhyNotReplace,
                MayBeCutOff = definition is not null && ConversionEstimate.MayBeCutOff(definition.Length, _options.ConvertMaxAnswerTokens)
            };
        }
    }
}

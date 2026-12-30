using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using MDBNavigator.SharedKernel;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Assistant.AskAssistant
{
    // Not a ConnectionRequestHandler: when the assistant is off, the answer comes before any database is opened.
    public class AskAssistantHandler : IQueryHandler<AskAssistantQuery, AssistantAnswerDto>
    {
        private readonly IDatabaseConnector _connector;
        private readonly IAssistantClient _client;
        private readonly IAssistantQuota _quota;
        private readonly AssistantOptions _options;

        public AskAssistantHandler(IDatabaseConnector connector, IAssistantClient client, IAssistantQuota quota, AssistantOptions options)
        {
            _connector = connector;
            _client = client;
            _quota = quota;
            _options = options;
        }

        public async Task<AssistantAnswerDto> Handle(AskAssistantQuery request, CancellationToken cancellationToken)
        {
            if (!_client.IsEnabled)
            {
                throw new ObjectNotFoundException("The AI assistant is not set up on this server.");
            }

            // Only the names and types of tables, views and columns are read, never rows. Errors pass through as for any
            // schema request (NotConnected, refusals).
            CompletionSchema schema;
            // The prompt names the database type, so the model writes its dialect.
            ServerType serverType;
            // The prompts of MySQL, SQLite and MongoDB also name the product and its version, and SQLite's says when nothing can be changed.
            string productName;
            bool isReadOnly;
            // MongoDB's: what the app takes of its shell's language.
            ICommandLanguage? language;
            await using (var database = await _connector.OpenAsync(request.SessionId, request.ConnectionId, request.DatabaseName, cancellationToken))
            {
                schema = await database.Schema.GetCompletionSchema(cancellationToken);
                serverType = database.ServerType;
                productName = database.ProductName;
                isReadOnly = database.IsReadOnly;
                language = database.Language;
            }

            // Tables the user's own text names come first, in case the schema is cut.
            var focus = (request.Task == AssistantTask.Write ? request.Question : request.Sql) ?? "";
            var schemaText = AssistantSchemaText.Build(schema, focus, _options.MaxSchemaChars, AssistantPrompts.SearchPathLabel(serverType));

            // After the schema read, so a failed open uses up nothing.
            var userId = SessionKey.UserIdOf(request.SessionId);
            _quota.Take(userId, request.IsGuest);

            AssistantCompletion completion;
            try
            {
                completion = await _client.Complete(
                    AssistantPrompts.For(serverType, request.Task, schemaText.Text, request.Question, request.Sql, request.Error, productName, isReadOnly, language?.Rules),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is AssistantUnavailableException or OperationCanceledException)
            {
                // Nothing was answered, so it cost the user nothing.
                _quota.GiveBack(userId);
                throw;
            }

            var (text, sql) = AssistantAnswerParser.Parse(request.Task, completion.Content);
            return new AssistantAnswerDto
            {
                Text = text,
                Sql = sql,
                // A model knows the whole of mongosh, and no prompt keeps it from using that. The user sees it before trying, and can ask again:
                // that costs one of the day's requests, so the app doesn't do it by itself.
                Problem = sql is null ? null : language?.ProblemOf(sql),
                Provider = completion.Provider,
                SchemaTruncated = schemaText.Truncated,
                CutOff = completion.CutOff
            };
        }
    }
}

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
        // ExplainPlan: at most this many tables and views go along. A plan rarely has more.
        private const int MaxPlanRelations = 20;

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

            // Tables the user's own text names come first, in case the schema is cut. ExplainPlan sends only those that its texts name.
            var focus = request.Task switch
            {
                AssistantTask.Write => request.Question,
                AssistantTask.ExplainPlan => request.Sql + "\n" + request.Plan,
                _ => request.Sql
            } ?? "";

            // Only the names and types of tables, views and columns are read, and for ExplainPlan the indexes, never rows. Errors pass through as for any
            // schema request (NotConnected, refusals).
            CompletionSchema schema;
            // The prompt names the database type, so the model writes its dialect.
            ServerType serverType;
            // The prompts of MySQL, SQLite, MongoDB and Oracle also name the product and its version, SQLite's says when nothing can be changed, and
            // Oracle's what the version doesn't have.
            string productName;
            bool isReadOnly;
            string? versionNotes;
            // MongoDB's: what the app takes of its shell's language.
            ICommandLanguage? language;
            IReadOnlyList<IndexKey> indexKeys = [];
            await using (var database = await _connector.OpenAsync(request.SessionId, request.ConnectionId, request.DatabaseName, cancellationToken))
            {
                schema = await database.Schema.GetCompletionSchema(cancellationToken);
                serverType = database.ServerType;
                productName = database.ProductName;
                isReadOnly = database.IsReadOnly;
                versionNotes = database.VersionNotes;
                language = database.Language;
                if (request.Task == AssistantTask.ExplainPlan)
                {
                    if (language is not null)
                    {
                        throw new InvalidScriptException("This database has no query plans here.");
                    }
                    schema = Named(schema, focus);
                    indexKeys = await database.Schema.GetIndexKeys(schema.Relations.Select(relation => relation.Name).Distinct().ToList(), cancellationToken);
                }
            }

            var schemaText = AssistantSchemaText.Build(schema, focus, _options.MaxSchemaChars, AssistantPrompts.SearchPathLabel(serverType));
            var indexText = request.Task == AssistantTask.ExplainPlan
                ? AssistantIndexText.Build(indexKeys, schema.Relations, schema.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                : null;

            // After the schema read, so a failed open uses up nothing.
            var userId = SessionKey.UserIdOf(request.SessionId);
            _quota.Take(userId, request.IsGuest);

            AssistantCompletion completion;
            try
            {
                completion = await _client.Complete(
                    AssistantPrompts.For(serverType, request.Task, schemaText.Text, request.Question, request.Sql, request.Error, productName, isReadOnly, language?.Rules,
                        request.Plan, indexText, versionNotes),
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

        // The relations that the query or its plan names. One can be here by mistake, because a column or an alias has its name: that costs a
        // line and does no harm.
        private static CompletionSchema Named(CompletionSchema schema, string text) => new()
        {
            SearchPath = schema.SearchPath,
            Schemas = schema.Schemas,
            Relations = schema.Relations.Where(relation => AssistantSchemaText.IsNamedIn(text, relation.Name)).Take(MaxPlanRelations).ToList(),
            Functions = schema.Functions,
            CaseSensitive = schema.CaseSensitive,
            Truncated = schema.Truncated
        };
    }
}

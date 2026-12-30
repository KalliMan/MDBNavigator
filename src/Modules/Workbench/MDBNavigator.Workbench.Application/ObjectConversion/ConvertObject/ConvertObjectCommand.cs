using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using MDBNavigator.Providers.Abstractions.Schema;
using MDBNavigator.SharedKernel;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.Assistant;
using System.Globalization;

namespace MDBNavigator.Workbench.Application.ObjectConversion.ConvertObject
{
    // IsGuest comes from the controller, which refuses guests; the quota wants it all the same.
    public record ConvertObjectCommand(string SessionId, bool IsGuest, string SourceConnectionId, string SourceDatabase, string SourceSchema,
        string SourceName, ObjectKind Kind, string TargetConnectionId, string TargetDatabase, string TargetSchema, string TargetName,
        bool Replace) : ICommand<ConversionDto>;

    // Rewrites a definition for another database type. Nothing is written to either database.
    public class ConvertObjectCommandHandler : ICommandHandler<ConvertObjectCommand, ConversionDto>
    {
        private readonly IDatabaseConnector _connector;
        private readonly IAssistantClient _client;
        private readonly IAssistantQuota _quota;
        private readonly AssistantOptions _options;

        public ConvertObjectCommandHandler(IDatabaseConnector connector, IAssistantClient client, IAssistantQuota quota, AssistantOptions options)
        {
            _connector = connector;
            _client = client;
            _quota = quota;
            _options = options;
        }

        // What is read from the two databases; they are closed before the AI service is asked.
        private sealed record Read(ObjectSource Source, ObjectTarget Target, CompletionSchema SourceSchema, CompletionSchema TargetSchema,
            ServerType SourceType, string SourceProduct, ServerType TargetType, string TargetProduct, string? Rules);

        public async Task<ConversionDto> Handle(ConvertObjectCommand request, CancellationToken cancellationToken)
        {
            if (!_client.IsEnabled)
            {
                throw new ObjectNotFoundException("The AI assistant is not set up on this server.");
            }

            var read = await ReadBoth(request, cancellationToken);
            if (WhyNot(request, read) is { } whyNot)
            {
                return new ConversionDto { NotConverted = whyNot };
            }
            var definition = read.Source.Text!;

            // The source's tables that the definition names get at most half of the room, the target's the rest.
            var sourceText = AssistantSchemaText.Build(Named(read.SourceSchema, definition, request.SourceSchema, request.SourceName), definition,
                _options.MaxSchemaChars / 2, AssistantPrompts.SearchPathLabel(read.SourceType));
            var targetText = AssistantSchemaText.Build(read.TargetSchema, definition,
                Math.Max(0, _options.MaxSchemaChars - sourceText.Text.Length), AssistantPrompts.SearchPathLabel(read.TargetType));
            var prompt = ConversionPrompts.For(new ConversionPromptInput(request.Kind, read.SourceType, read.SourceProduct, read.TargetType,
                read.TargetProduct, read.Target.Scripts.QualifiedName, read.Source.Facts, definition, sourceText.Text, targetText.Text, read.Rules));

            // After the reads, so a failed open uses up nothing.
            var userId = SessionKey.UserIdOf(request.SessionId);
            _quota.Take(userId, request.IsGuest);

            AssistantCompletion completion;
            try
            {
                completion = await _client.Complete(prompt, cancellationToken,
                    new AssistantCallLimits(_options.ConvertMaxAnswerTokens, _options.ConvertTimeoutSeconds));
            }
            catch (AssistantUnavailableException ex) when (ex.TimedOut)
            {
                // Nothing was answered here either. A long definition is the likely reason, so the user is told what ran out.
                _quota.GiveBack(userId);
                return new ConversionDto
                {
                    NotConverted = $"The AI service didn't answer within {Number(_options.ConvertTimeoutSeconds)} seconds, so there is no script. The time is Assistant:ConvertTimeoutSeconds on the server."
                };
            }
            catch (Exception ex) when (ex is AssistantUnavailableException or OperationCanceledException)
            {
                // Nothing was answered, so it cost the user nothing.
                _quota.GiveBack(userId);
                throw;
            }

            var schemaTruncated = sourceText.Truncated || targetText.Truncated;
            var answer = ConversionAnswerParser.Parse(completion);
            if (!answer.IsComplete)
            {
                return new ConversionDto
                {
                    NotConverted = $"The AI's answer was cut off, so there is no script. The limit is {Number(_options.ConvertMaxAnswerTokens)} tokens (Assistant:ConvertMaxAnswerTokens on the server).",
                    Provider = completion.Provider,
                    SchemaTruncated = schemaTruncated
                };
            }
            var aiChecks = answer.Checks.Select(text => new ConversionCheck("Check", text));
            if (answer.Statement is not { } statement)
            {
                return new ConversionDto
                {
                    NotConverted = "The AI service gave no script.",
                    Checks = aiChecks.ToList(),
                    Provider = completion.Provider,
                    SchemaTruncated = schemaTruncated
                };
            }

            NewObject? created = null;
            string? whyNotCreate = null;
            try
            {
                created = read.Target.Scripts.Read(statement);
            }
            catch (InvalidScriptException ex)
            {
                whyNotCreate = ex.Message;
            }

            var checks = ConversionMissing.Of(read.SourceSchema, read.TargetSchema, definition, statement, request.SourceName)
                .Select(text => new ConversionCheck("Missing", text))
                .ToList();
            if (created is not null && created.Kind != request.Kind)
            {
                checks.Add(new ConversionCheck("Changed", $"The {Word(request.Kind)} became a {Word(created.Kind)}."));
            }
            checks.AddRange(aiChecks);

            var comments = checks.Select(check => check.Text)
                .Prepend($"Converted from {read.SourceProduct} by {completion.Provider}. Check it before you run it.")
                .Select(ScriptComment.Of)
                .ToList();

            var script = created is not null
                ? read.Target.Scripts.ForEditor(created, request.Replace && read.Target.Existing is not null, comments)
                : Commented(read.TargetType, comments) + statement;

            return new ConversionDto
            {
                Statement = read.Target.WhyNotCreate is null ? created?.Statement : null,
                WhyNotCreate = whyNotCreate ?? read.Target.WhyNotCreate,
                Script = script,
                Checks = checks,
                Provider = completion.Provider,
                SchemaTruncated = schemaTruncated
            };
        }

        private async Task<Read> ReadBoth(ConvertObjectCommand request, CancellationToken cancellationToken)
        {
            await using var source = await _connector.OpenAsync(request.SessionId, request.SourceConnectionId, request.SourceDatabase, cancellationToken);
            await using var target = await _connector.OpenAsync(request.SessionId, request.TargetConnectionId, request.TargetDatabase, cancellationToken);
            return new Read(
                await source.Conversion.ReadSource(request.Kind, request.SourceSchema, request.SourceName, cancellationToken),
                await target.Conversion.ReadTarget(request.Kind, request.TargetSchema, request.TargetName, cancellationToken),
                await source.Schema.GetCompletionSchema(cancellationToken),
                await target.Schema.GetCompletionSchema(cancellationToken),
                source.ServerType, source.ProductName, target.ServerType, target.ProductName, target.Language?.Rules);
        }

        // The first reason against asking the AI service, or null. None of them uses up a request.
        private static string? WhyNot(ConvertObjectCommand request, Read read)
        {
            if (read.Source.Text is not { } definition)
            {
                return read.Source.WhyNot;
            }
            if (definition.Length > ConversionLimits.DefinitionMaxLength)
            {
                return $"The definition has {Number(definition.Length)} characters. At most {Number(ConversionLimits.DefinitionMaxLength)} can be converted.";
            }
            var product = Unversioned(read.SourceProduct);
            if (product == Unversioned(read.TargetProduct))
            {
                return $"Both servers are {product}. Use Query Definition and run the script on the other one.";
            }
            if (read.Target.Problem is { } problem)
            {
                return problem;
            }
            if (read.Target.Existing is { } existing && (!request.Replace || existing.WhyNotReplace is not null))
            {
                return $"{request.TargetSchema}.{request.TargetName} already exists ({existing.Kind}). "
                    + (existing.WhyNotReplace ?? "Use another name, or replace the existing one.");
            }
            return null;
        }

        // "MySQL 8.4" is "MySQL".
        private static string Unversioned(string product)
        {
            var last = product.LastIndexOf(' ');
            return last > 0 && last + 1 < product.Length && char.IsAsciiDigit(product[last + 1]) ? product[..last] : product;
        }

        // The relations that the definition names, without the object itself.
        private static CompletionSchema Named(CompletionSchema schema, string definition, string ownSchema, string ownName) => new()
        {
            SearchPath = schema.SearchPath,
            Schemas = schema.Schemas,
            Relations = schema.Relations
                .Where(relation => AssistantSchemaText.IsNamedIn(definition, relation.Name)
                    && !(relation.Schema == ownSchema && relation.Name == ownName))
                .ToList(),
            Functions = schema.Functions,
            CaseSensitive = schema.CaseSensitive,
            Truncated = schema.Truncated
        };

        // For a text that the app can't read as one statement, so the provider can't write it either.
        private static string Commented(ServerType serverType, IEnumerable<string> comments)
        {
            var marker = serverType == ServerType.MongoDB ? "// " : "-- ";
            return string.Concat(comments.Select(comment => marker + comment + "\n"));
        }

        private static string Word(ObjectKind kind) => kind.ToString().ToLowerInvariant();

        private static string Number(int number) => number.ToString("N0", CultureInfo.InvariantCulture);
    }
}

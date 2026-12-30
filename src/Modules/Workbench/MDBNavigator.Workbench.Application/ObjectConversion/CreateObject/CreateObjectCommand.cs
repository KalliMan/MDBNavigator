using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Data.Common;

namespace MDBNavigator.Workbench.Application.ObjectConversion.CreateObject
{
    // Kind: the source's; the statement may make the other kind of routine. Statement: what convert gave and the user reviewed. It
    // must not be logged.
    public record CreateObjectCommand(string SessionId, ObjectKind Kind, string TargetConnectionId, string TargetDatabase, string TargetSchema,
        string TargetName, bool Replace, string Statement) : ICommand<ObjectCreatedDto>;

    // Creates the reviewed object on the target. The browser sends the statement back, so it is checked again as if it were new. A
    // database's refusal is an answer for the report, not an HTTP error.
    public class CreateObjectCommandHandler : ICommandHandler<CreateObjectCommand, ObjectCreatedDto>
    {
        private const int ScriptTimeoutSeconds = 30;
        private static readonly TimeSpan CreateTimeout = TimeSpan.FromSeconds(45);
        private static readonly TimeSpan RestoreTimeout = TimeSpan.FromSeconds(15);

        private readonly IDatabaseConnector _connector;
        private readonly IDatabaseErrorDescriber _errorDescriber;
        private readonly ILogger<CreateObjectCommandHandler> _logger;

        public CreateObjectCommandHandler(IDatabaseConnector connector, IDatabaseErrorDescriber errorDescriber, ILogger<CreateObjectCommandHandler> logger)
        {
            _connector = connector;
            _errorDescriber = errorDescriber;
            _logger = logger;
        }

        public async Task<ObjectCreatedDto> Handle(CreateObjectCommand request, CancellationToken cancellationToken)
        {
            await using var target = await _connector.OpenAsync(request.SessionId, request.TargetConnectionId, request.TargetDatabase, cancellationToken);
            var found = await target.Conversion.ReadTarget(request.Kind, request.TargetSchema, request.TargetName, cancellationToken);
            // InvalidScriptException, a 400: the app only sends a statement here that it has read before.
            var created = found.Scripts.Read(request.Statement);
            if (WhyNot(request, found) is { } whyNot)
            {
                return Failed(whyNot);
            }

            try
            {
                await target.Conversion.CheckStatement(created, cancellationToken);
            }
            catch (DbException ex)
            {
                LogFailed(ex);
                return Failed(_errorDescriber.Describe(ex));
            }

            var steps = found.Scripts.ForCreate(created, found.Existing is not null);
            // Not the request's token: a closed tab must not stop between DROP and CREATE.
            using var timeout = new CancellationTokenSource(CreateTimeout);
            for (var i = 0; i < steps.Scripts.Count; i++)
            {
                try
                {
                    await Run(target, steps.Scripts[i], timeout.Token);
                }
                catch (Exception ex)
                {
                    LogFailed(ex);
                    return await AfterFailure(request, found, steps, i, ex, timeout.IsCancellationRequested);
                }
            }
            return new ObjectCreatedDto { Status = "Created", Note = steps.Note };
        }

        // The first reason against creating it, or null.
        private static string? WhyNot(CreateObjectCommand request, ObjectTarget found)
            => found.Problem ?? found.WhyNotCreate
                ?? (found.Existing is not { } existing ? null
                    : !request.Replace ? $"{request.TargetSchema}.{request.TargetName} already exists. It was made after the check."
                    : existing.WhyNotReplace);

        private static async Task Run(IDatabaseClient target, string script, CancellationToken ct)
        {
            // To its end: only then has the server run all of it.
            await foreach (var _ in target.Queries.StreamQuery(script, batchSize: 100, commandTimeoutSeconds: ScriptTimeoutSeconds, ct: ct))
            {
            }
        }

        private async Task<ObjectCreatedDto> AfterFailure(CreateObjectCommand request, ObjectTarget found, CreateSteps steps, int failed, Exception ex, bool timedOut)
        {
            var status = timedOut || IsUnanswered(ex) ? "Unknown" : "Failed";
            var error = timedOut ? $"The server didn't answer within {CreateTimeout.TotalSeconds:0} seconds." : _errorDescriber.Describe(ex);
            var old = found.Existing?.Kind;

            if (steps.OldGoneAfter is { } goneAfter && failed >= goneAfter)
            {
                return await Restore(request, steps.OldDefinition!) switch
                {
                    Restored.NotNeeded => new ObjectCreatedDto { Status = status, Error = error },
                    Restored.Yes => new ObjectCreatedDto { Status = status, Error = error, Note = $"The old {old} was made again. {steps.Note}".TrimEnd() },
                    _ => new ObjectCreatedDto { Status = status, Error = error, OldDefinition = steps.OldDefinition }
                };
            }
            // Only a routine of the other kind has a script behind the CREATE and nothing to restore: the DROP of the old one. The new
            // object is there by then, so this is "Created", or the report would deny it.
            if (steps.OldGoneAfter is null && failed > 0)
            {
                var dropped = status == "Unknown" ? $"It isn't known whether the old {old} was dropped" : $"The old {old} wasn't dropped";
                return new ObjectCreatedDto { Status = "Created", Note = $"{dropped}: {error}" };
            }
            return new ObjectCreatedDto { Status = status, Error = error };
        }

        private enum Restored
        {
            // Something has the name: the DROP failed, or the CREATE worked although its answer never came.
            NotNeeded,
            Yes,
            No
        }

        // On a connection of its own: the one that failed may be broken, or still busy.
        private async Task<Restored> Restore(CreateObjectCommand request, string oldDefinition)
        {
            using var timeout = new CancellationTokenSource(RestoreTimeout);
            try
            {
                await using var target = await _connector.OpenAsync(request.SessionId, request.TargetConnectionId, request.TargetDatabase, timeout.Token);
                if ((await target.Conversion.ReadTarget(request.Kind, request.TargetSchema, request.TargetName, timeout.Token)).Existing is not null)
                {
                    return Restored.NotNeeded;
                }
                await Run(target, oldDefinition, timeout.Token);
                return Restored.Yes;
            }
            catch (Exception ex)
            {
                // Whatever it was, the user must get the old definition.
                _logger.LogWarning("The object that a conversion replaced could not be made again: {Error}", LoggedError.Summary(ex));
                return Restored.No;
            }
        }

        private static ObjectCreatedDto Failed(string error) => new() { Status = "Failed", Error = error };

        // Never the statement or the error's text: both can hold what belongs to the user.
        private void LogFailed(Exception ex) => _logger.LogWarning("Creating a converted object failed: {Error}", LoggedError.Summary(ex));

        // Whether the server's answer is missing, so that the object may be there: a timeout or a broken connection, which the drivers
        // wrap in exceptions of their own. (A SocketException is a Win32Exception, and SqlClient's timeout has one inside.)
        private static bool IsUnanswered(Exception exception)
        {
            for (Exception? ex = exception; ex is not null; ex = ex.InnerException)
            {
                if (ex is ChangesKeptException or OperationCanceledException or TimeoutException or IOException or Win32Exception)
                {
                    return true;
                }
            }
            return false;
        }
    }
}

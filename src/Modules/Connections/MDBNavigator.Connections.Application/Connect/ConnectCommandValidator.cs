using FluentValidation;
using MDBNavigator.Connections.Application.SavedConnections;
using MDBNavigator.Connections.Domain;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Connections.Application.Connect
{
    public class ConnectCommandValidator : AbstractValidator<ConnectCommand>
    {
        public ConnectCommandValidator()
        {
            RuleFor(x => x.SessionId).NotEmpty().WithMessage("SessionId is required.");
            RuleFor(x => x.ConnectionSettings.ServerType).NotEqual(ServerType.None).WithMessage("ServerType is missing or not supported.");
            // SQLite has none of these four: DatabaseConnector refuses them there, for a reconnect too, which has no validator.
            When(x => ServerTypes.UsesNetwork(x.ConnectionSettings.ServerType), () =>
            {
                RuleFor(x => x.ConnectionSettings.ServerName).NotEmpty().WithMessage("ServerName is required.");
                RuleFor(x => x.ConnectionSettings.UserName).NotEmpty().When(x => !x.ConnectionSettings.IsWithoutSignIn).WithMessage("UserName is required.");
                // With a saved connection id, an empty password means "the remembered one" (checked by RememberedPassword).
                RuleFor(x => x.ConnectionSettings.Password).NotEmpty().When(x => x.SavedConnectionId is null && !x.ConnectionSettings.IsWithoutSignIn)
                    .WithMessage(RememberedPassword.RequiredMessage);
                RuleFor(x => x.ConnectionSettings.Password).Empty().When(x => x.ConnectionSettings.IsWithoutSignIn)
                    .WithMessage(RememberedPassword.NeedsUserMessage);
                RuleFor(x => x.ConnectionSettings.Port).GreaterThan(0).WithMessage("Port must be a positive integer.");
                // Oracle's service name is needed; nothing for the other server types.
                RuleFor(x => x.ConnectionSettings.DatabaseName).Custom((databaseName, context) =>
                {
                    if (ServiceName.ProblemFor(context.InstanceToValidate.ConnectionSettings.ServerType, databaseName) is { } problem)
                    {
                        context.AddFailure(problem);
                    }
                });
            });
            // None (an unknown name) fits no server type but SQLite, which has no other. A missing server type has its own message above.
            RuleFor(x => x.ConnectionSettings.EffectiveEncryption).Custom((encryption, context) =>
            {
                if (encryption.ProblemFor(context.InstanceToValidate.ConnectionSettings.ServerType) is { } problem)
                {
                    context.AddFailure(problem);
                }
            });
            RuleFor(x => x.ConnectionSettings.DatabaseName).MaximumLength(SavedConnectionLimits.DatabaseNameMaxLength)
                .WithMessage($"DatabaseName must be at most {SavedConnectionLimits.DatabaseNameMaxLength} characters.")
                // One message about the name is enough: a bad service name already has its own above.
                .When(x => ServiceName.ProblemFor(x.ConnectionSettings.ServerType, x.ConnectionSettings.DatabaseName) is null);
        }
    }
}

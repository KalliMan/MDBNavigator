using FluentValidation;
using MDBNavigator.Connections.Domain;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Connections.Application.SavedConnections
{
    // Lengths are checked on the trimmed value: the handlers store trimmed values, so this is what ends up in the column.
    public class SavedConnectionInputValidator : AbstractValidator<SavedConnectionInput>
    {
        public SavedConnectionInputValidator()
        {
            RuleFor(x => x.Name).Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Name is required.");
            RuleFor(x => x.Name).Must(n => n.Trim().Length <= SavedConnectionLimits.NameMaxLength)
                .When(x => !string.IsNullOrWhiteSpace(x.Name))
                .WithMessage($"Name must be at most {SavedConnectionLimits.NameMaxLength} characters.");

            RuleFor(x => x.ServerType).NotEqual(ServerType.None).WithMessage("ServerType is missing or not supported.");
            RuleFor(x => x.ServerType).Must(ServerTypes.UsesNetwork)
                .WithMessage(x => $"A {ServerTypes.NameOf(x.ServerType)} connection can't be saved.");

            RuleFor(x => x.ServerName).Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("ServerName is required.");
            RuleFor(x => x.ServerName).Must(n => n.Trim().Length <= SavedConnectionLimits.ServerNameMaxLength)
                .When(x => !string.IsNullOrWhiteSpace(x.ServerName))
                .WithMessage($"ServerName must be at most {SavedConnectionLimits.ServerNameMaxLength} characters.");

            RuleFor(x => x.Port).InclusiveBetween(1, 65535).WithMessage("Port must be between 1 and 65535.");

            // Oracle's service name is needed; nothing for the other server types.
            RuleFor(x => x.DatabaseName).Custom((databaseName, context) =>
            {
                if (ServiceName.ProblemFor(context.InstanceToValidate.ServerType, databaseName) is { } problem)
                {
                    context.AddFailure(nameof(SavedConnectionInput.DatabaseName), problem);
                }
            });
            RuleFor(x => x.DatabaseName).Must(n => n!.Trim().Length <= SavedConnectionLimits.DatabaseNameMaxLength)
                .When(x => !string.IsNullOrWhiteSpace(x.DatabaseName) && ServiceName.ProblemFor(x.ServerType, x.DatabaseName) is null)
                .WithMessage($"DatabaseName must be at most {SavedConnectionLimits.DatabaseNameMaxLength} characters.");

            RuleFor(x => x.UserName).Must(n => !string.IsNullOrWhiteSpace(n)).When(x => !ServerTypes.SignInIsOptional(x.ServerType))
                .WithMessage("UserName is required.");
            RuleFor(x => x.UserName).Must(n => n.Trim().Length <= SavedConnectionLimits.UserNameMaxLength)
                .When(x => !string.IsNullOrWhiteSpace(x.UserName))
                .WithMessage($"UserName must be at most {SavedConnectionLimits.UserNameMaxLength} characters.");

            RuleFor(x => x.Color).Must(c => SavedConnection.IsHexColor(c!))
                .When(x => !string.IsNullOrEmpty(x.Color))
                .WithMessage("Color must be a hex color like #16a34a.");

            // None (an unknown name) fits no server type. A missing server type has its own message above.
            RuleFor(x => x.Encryption).Custom((encryption, context) =>
            {
                if (encryption?.ProblemFor(context.InstanceToValidate.ServerType) is { } problem)
                {
                    context.AddFailure(nameof(SavedConnectionInput.Encryption), problem);
                }
            });

            // Not trimmed: passwords are used exactly as typed.
            RuleFor(x => x.Password).Must(p => p!.Length <= SavedConnectionLimits.PasswordMaxLength)
                .When(x => !string.IsNullOrEmpty(x.Password))
                .WithMessage($"Password must be at most {SavedConnectionLimits.PasswordMaxLength} characters.");
            RuleFor(x => x.Password).Must(string.IsNullOrEmpty)
                .When(x => ServerTypes.SignInIsOptional(x.ServerType) && string.IsNullOrWhiteSpace(x.UserName))
                .WithMessage(RememberedPassword.NeedsUserMessage);
        }
    }
}

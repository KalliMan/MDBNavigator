using FluentValidation;

namespace MDBNavigator.Workbench.Application.ObjectConversion.CreateObject
{
    public class CreateObjectCommandValidator : AbstractValidator<CreateObjectCommand>
    {
        public CreateObjectCommandValidator()
        {
            RuleFor(x => x.Kind).IsInEnum().WithMessage("Kind must be Procedure, Function or View.");
            RuleFor(x => x.TargetConnectionId).NotEmpty().WithMessage("TargetConnectionId is required.");
            RuleFor(x => x.TargetDatabase).NotEmpty().WithMessage("TargetDatabase is required.");
            RuleFor(x => x.TargetSchema).NotEmpty().WithMessage("TargetSchema is required.");
            RuleFor(x => x.TargetName).NotEmpty().WithMessage("TargetName is required.");
            RuleFor(x => x.Statement).NotEmpty().WithMessage("Statement is required.");
            RuleFor(x => x.Statement).MaximumLength(ConversionLimits.StatementMaxLength)
                .WithMessage($"Statement can have at most {ConversionLimits.StatementMaxLength} characters.");
        }
    }
}

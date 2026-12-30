using FluentValidation;

namespace MDBNavigator.Workbench.Application.ObjectConversion.CheckConversion
{
    public class CheckConversionQueryValidator : AbstractValidator<CheckConversionQuery>
    {
        public CheckConversionQueryValidator()
        {
            RuleFor(x => x.SourceConnectionId).NotEmpty().WithMessage("SourceConnectionId is required.");
            RuleFor(x => x.SourceDatabase).NotEmpty().WithMessage("SourceDatabase is required.");
            RuleFor(x => x.SourceSchema).NotEmpty().WithMessage("SourceSchema is required.");
            RuleFor(x => x.SourceName).NotEmpty().WithMessage("SourceName is required.");
            RuleFor(x => x.Kind).IsInEnum().WithMessage("Kind must be Procedure, Function or View.");
            RuleFor(x => x.TargetConnectionId).NotEmpty().WithMessage("TargetConnectionId is required.");
            RuleFor(x => x.TargetDatabase).NotEmpty().WithMessage("TargetDatabase is required.");
            RuleFor(x => x.TargetSchema).NotEmpty().WithMessage("TargetSchema is required.");
            RuleFor(x => x.TargetName).NotEmpty().WithMessage("TargetName is required.");
        }
    }
}

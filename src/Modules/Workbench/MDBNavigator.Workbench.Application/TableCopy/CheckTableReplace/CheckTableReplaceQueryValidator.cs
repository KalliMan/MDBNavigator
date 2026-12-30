using FluentValidation;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopyBatch;

namespace MDBNavigator.Workbench.Application.TableCopy.CheckTableReplace
{
    // The shape of the request, as StartTableCopyBatchCommandValidator has it; both database types may be the same.
    public class CheckTableReplaceQueryValidator : AbstractValidator<CheckTableReplaceQuery>
    {
        public CheckTableReplaceQueryValidator()
        {
            RuleFor(x => x.SourceConnectionId).NotEmpty().WithMessage("SourceConnectionId is required.");
            RuleFor(x => x.SourceDatabase).NotEmpty().WithMessage("SourceDatabase is required.");
            RuleFor(x => x.SourceSchema).NotEmpty().WithMessage("SourceSchema is required.");
            RuleFor(x => x.TargetConnectionId).NotEmpty().WithMessage("TargetConnectionId is required.");
            RuleFor(x => x.TargetDatabase).NotEmpty().WithMessage("TargetDatabase is required.");
            RuleFor(x => x.TargetSchema).NotEmpty().WithMessage("TargetSchema is required.");
            RuleFor(x => x.Tables).MustBeABatch();

            RuleFor(x => x).Must(x => !(string.Equals(x.SourceConnectionId, x.TargetConnectionId, StringComparison.Ordinal)
                    && string.Equals(x.SourceDatabase, x.TargetDatabase, StringComparison.Ordinal)
                    && string.Equals(x.SourceSchema, x.TargetSchema, StringComparison.Ordinal)))
                .WithMessage("The tables keep their names, so they need another database or schema.");
        }
    }
}

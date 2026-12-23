using FluentValidation;
using MDBNavigator.Connections.Contracts;

namespace MDBNavigator.Workbench.Application.TableCopy.ReviewTableCopy
{
    // The shape of the request, as StartTableCopyCommandValidator has it, but no limit for the target's name: that it is too long is
    // an answer of the review, next to everything else that speaks against the copy.
    public class ReviewTableCopyQueryValidator : AbstractValidator<ReviewTableCopyQuery>
    {
        public ReviewTableCopyQueryValidator(IDatabaseConnector connector)
        {
            RuleFor(x => x.SourceConnectionId).NotEmpty().WithMessage("SourceConnectionId is required.");
            RuleFor(x => x.SourceDatabase).NotEmpty().WithMessage("SourceDatabase is required.");
            RuleFor(x => x.SourceSchema).NotEmpty().WithMessage("SourceSchema is required.");
            RuleFor(x => x.SourceTable).NotEmpty().WithMessage("SourceTable is required.");
            RuleFor(x => x.TargetConnectionId).NotEmpty().WithMessage("TargetConnectionId is required.");
            RuleFor(x => x.TargetDatabase).NotEmpty().WithMessage("TargetDatabase is required.");
            RuleFor(x => x.TargetSchema).NotEmpty().WithMessage("TargetSchema is required.");
            RuleFor(x => x.TargetTable).NotEmpty().WithMessage("TargetTable is required.");
            RuleFor(x => x.Mode).IsInEnum().WithMessage("Mode must be Create or Append.");

            // A copy within one type finds out what it has to say while it runs. A connection that is gone is no bad request here:
            // opening it says so (NotConnected).
            RuleFor(x => x).Must(x => connector.ServerTypeOf(x.SessionId, x.SourceConnectionId) is not { } source
                    || source != connector.ServerTypeOf(x.SessionId, x.TargetConnectionId))
                .WithMessage("Only a copy to another database type has a review.");
        }
    }
}

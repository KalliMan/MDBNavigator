using FluentValidation;
using MDBNavigator.Connections.Contracts;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopyBatch;

namespace MDBNavigator.Workbench.Application.TableCopy.ReviewTableCopyBatch
{
    // The shape of the request, as ReviewTableCopyQueryValidator and StartTableCopyBatchCommandValidator have it.
    public class ReviewTableCopyBatchQueryValidator : AbstractValidator<ReviewTableCopyBatchQuery>
    {
        public ReviewTableCopyBatchQueryValidator(IDatabaseConnector connector)
        {
            RuleFor(x => x.SourceConnectionId).NotEmpty().WithMessage("SourceConnectionId is required.");
            RuleFor(x => x.SourceDatabase).NotEmpty().WithMessage("SourceDatabase is required.");
            RuleFor(x => x.SourceSchema).NotEmpty().WithMessage("SourceSchema is required.");
            RuleFor(x => x.TargetConnectionId).NotEmpty().WithMessage("TargetConnectionId is required.");
            RuleFor(x => x.TargetDatabase).NotEmpty().WithMessage("TargetDatabase is required.");
            RuleFor(x => x.TargetSchema).NotEmpty().WithMessage("TargetSchema is required.");
            RuleFor(x => x.Tables).MustBeABatch();
            RuleFor(x => x.Mode).IsInEnum().WithMessage("Mode isn't one of Create, Append and Replace.");

            // As for one table: a connection that is gone is no bad request here, opening it says so (NotConnected).
            RuleFor(x => x).Must(x => connector.ServerTypeOf(x.SessionId, x.SourceConnectionId) is not { } source
                    || source != connector.ServerTypeOf(x.SessionId, x.TargetConnectionId))
                .WithMessage("Only a copy to another database type has a review.");
        }
    }
}

using FluentValidation;

namespace MDBNavigator.Workbench.Application.TableCopy.StartTableCopy
{
    // Only the shape of the request. Whether the tables exist and the columns fit is found out when the copy runs, with
    // both databases open, and reported as the copy's outcome.
    public class StartTableCopyCommandValidator : AbstractValidator<StartTableCopyCommand>
    {
        public StartTableCopyCommandValidator()
        {
            RuleFor(x => x.CopyId).NotEmpty().WithMessage("CopyId is required.");
            RuleFor(x => x.SourceConnectionId).NotEmpty().WithMessage("SourceConnectionId is required.");
            RuleFor(x => x.SourceDatabase).NotEmpty().WithMessage("SourceDatabase is required.");
            RuleFor(x => x.SourceSchema).NotEmpty().WithMessage("SourceSchema is required.");
            RuleFor(x => x.SourceTable).NotEmpty().WithMessage("SourceTable is required.");
            RuleFor(x => x.TargetConnectionId).NotEmpty().WithMessage("TargetConnectionId is required.");
            RuleFor(x => x.TargetDatabase).NotEmpty().WithMessage("TargetDatabase is required.");
            RuleFor(x => x.TargetSchema).NotEmpty().WithMessage("TargetSchema is required.");
            RuleFor(x => x.TargetTable).NotEmpty().WithMessage("TargetTable is required.");
            RuleFor(x => x.TargetTable).MaximumLength(TableCopyLimits.NameMaxLength)
                .WithMessage($"The table name can be at most {TableCopyLimits.NameMaxLength} characters.");
            RuleFor(x => x.Mode).IsInEnum().WithMessage("Mode must be Create or Append.");

            // Two different connections to the same server can't be compared cheaply, so only the same connection counts:
            // append mode between those would double the rows, which is documented, not prevented.
            RuleFor(x => x).Must(x => !(string.Equals(x.SourceConnectionId, x.TargetConnectionId, StringComparison.Ordinal)
                    && string.Equals(x.SourceDatabase, x.TargetDatabase, StringComparison.Ordinal)
                    && string.Equals(x.SourceSchema, x.TargetSchema, StringComparison.Ordinal)
                    && string.Equals(x.SourceTable, x.TargetTable, StringComparison.Ordinal)))
                .WithMessage("A table can't be copied into itself.");
        }
    }
}

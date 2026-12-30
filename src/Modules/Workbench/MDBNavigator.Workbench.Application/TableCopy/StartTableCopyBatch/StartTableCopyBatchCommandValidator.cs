using FluentValidation;

namespace MDBNavigator.Workbench.Application.TableCopy.StartTableCopyBatch
{
    // Only the shape of the request, as StartTableCopyCommandValidator. No limit for the length of a name: that one is too long for
    // the target is the outcome of that table, and the others are copied.
    public class StartTableCopyBatchCommandValidator : AbstractValidator<StartTableCopyBatchCommand>
    {
        public StartTableCopyBatchCommandValidator()
        {
            RuleFor(x => x.CopyId).NotEmpty().WithMessage("CopyId is required.");
            RuleFor(x => x.SourceConnectionId).NotEmpty().WithMessage("SourceConnectionId is required.");
            RuleFor(x => x.SourceDatabase).NotEmpty().WithMessage("SourceDatabase is required.");
            RuleFor(x => x.SourceSchema).NotEmpty().WithMessage("SourceSchema is required.");
            RuleFor(x => x.TargetConnectionId).NotEmpty().WithMessage("TargetConnectionId is required.");
            RuleFor(x => x.TargetDatabase).NotEmpty().WithMessage("TargetDatabase is required.");
            RuleFor(x => x.TargetSchema).NotEmpty().WithMessage("TargetSchema is required.");
            RuleFor(x => x.Tables).MustBeABatch();
            // The body's converter also reads numbers.
            RuleFor(x => x.Mode).IsInEnum().WithMessage("Mode isn't one of Create, Append and Replace.");

            // Only within one connection, as for one table. Through two connections to the same place each table fails: its name is taken.
            RuleFor(x => x).Must(x => !(string.Equals(x.SourceConnectionId, x.TargetConnectionId, StringComparison.Ordinal)
                    && string.Equals(x.SourceDatabase, x.TargetDatabase, StringComparison.Ordinal)
                    && string.Equals(x.SourceSchema, x.TargetSchema, StringComparison.Ordinal)))
                .WithMessage("The tables keep their names, so they need another database or schema.");
        }
    }

    // The list of tables, for the copy and for its review.
    internal static class BatchTablesRules
    {
        // The first broken rule only: the later ones need a list, and one message is enough.
        public static void MustBeABatch<T>(this IRuleBuilderInitial<T, IReadOnlyList<string>> tables)
            => tables.Cascade(CascadeMode.Stop)
                .Must(list => list is { Count: > 0 }).WithMessage("Pick at least one table.")
                .Must(list => list.Count <= TableCopyLimits.MaxTablesPerBatch)
                    .WithMessage($"At most {TableCopyLimits.MaxTablesPerBatch} tables can be copied at once.")
                .Must(list => !list.Any(string.IsNullOrWhiteSpace)).WithMessage("A table's name is missing.")
                .Must(list => list.Distinct(StringComparer.Ordinal).Count() == list.Count).WithMessage("A table is in the list twice.");
    }
}

using FluentValidation;

namespace MDBNavigator.Workbench.Application.TableData
{
    // The checks that need no table: the list's size and the shape of each change. The deeper ones (does the column
    // exist, is the key the right length) are the provider's, which knows the table.
    public class TableChangeInputsValidator : AbstractValidator<IReadOnlyList<TableChangeInput>>
    {
        public TableChangeInputsValidator()
        {
            RuleFor(x => x).NotEmpty().WithMessage("There are no changes.");
            RuleFor(x => x.Count).LessThanOrEqualTo(TableDataLimits.MaxChanges)
                .WithMessage($"At most {TableDataLimits.MaxChanges} changes at a time.");
            RuleForEach(x => x).ChildRules(change =>
            {
                change.RuleFor(c => c.Cells).NotNull().WithMessage("Each change needs its cells.");
                change.RuleForEach(c => c.Cells).ChildRules(cell =>
                    cell.RuleFor(c => c.Column).NotEmpty().WithMessage("Each cell needs its column."));
            });
        }
    }
}

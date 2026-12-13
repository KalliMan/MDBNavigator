using FluentValidation;

namespace MDBNavigator.Workbench.Application.TableData.GetTableRows
{
    public class GetTableRowsQueryValidator : AbstractValidator<GetTableRowsQuery>
    {
        public GetTableRowsQueryValidator()
        {
            RuleFor(x => x.ConnectionId).NotEmpty().WithMessage("ConnectionId is required.");
            RuleFor(x => x.DatabaseName).NotEmpty().WithMessage("Database is required.");
            RuleFor(x => x.Schema).NotEmpty().WithMessage("Schema is required.");
            RuleFor(x => x.Table).NotEmpty().WithMessage("Table is required.");
            RuleFor(x => x.Filter).MaximumLength(TableDataLimits.MaxFilterLength)
                .WithMessage($"The filter can be at most {TableDataLimits.MaxFilterLength} characters.");
        }
    }
}

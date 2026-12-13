using FluentValidation;

namespace MDBNavigator.Workbench.Application.TableData.GetTableChangesScript
{
    public class GetTableChangesScriptQueryValidator : AbstractValidator<GetTableChangesScriptQuery>
    {
        public GetTableChangesScriptQueryValidator()
        {
            RuleFor(x => x.ConnectionId).NotEmpty().WithMessage("ConnectionId is required.");
            RuleFor(x => x.DatabaseName).NotEmpty().WithMessage("Database is required.");
            RuleFor(x => x.Schema).NotEmpty().WithMessage("Schema is required.");
            RuleFor(x => x.Table).NotEmpty().WithMessage("Table is required.");
            RuleFor(x => x.Changes).SetValidator(new TableChangeInputsValidator());
        }
    }
}

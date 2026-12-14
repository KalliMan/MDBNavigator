using FluentValidation;

namespace MDBNavigator.Workbench.Application.CsvImport.GetCsvImportScript
{
    public class GetCsvImportScriptQueryValidator : AbstractValidator<GetCsvImportScriptQuery>
    {
        public GetCsvImportScriptQueryValidator()
        {
            RuleFor(x => x.ConnectionId).NotEmpty().WithMessage("ConnectionId is required.");
            RuleFor(x => x.DatabaseName).NotEmpty().WithMessage("Database is required.");
            RuleFor(x => x.Options).SetValidator(new CsvImportOptionsValidator());
        }
    }
}

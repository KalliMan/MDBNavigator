using FluentValidation;

namespace MDBNavigator.Workbench.Application.CsvImport.ImportCsv
{
    public class ImportCsvCommandValidator : AbstractValidator<ImportCsvCommand>
    {
        public ImportCsvCommandValidator()
        {
            RuleFor(x => x.ConnectionId).NotEmpty().WithMessage("ConnectionId is required.");
            RuleFor(x => x.DatabaseName).NotEmpty().WithMessage("Database is required.");
            RuleFor(x => x.Options).SetValidator(new CsvImportOptionsValidator());
        }
    }
}

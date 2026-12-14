using FluentValidation;

namespace MDBNavigator.Workbench.Application.CsvImport.PreviewCsv
{
    public class PreviewCsvQueryValidator : AbstractValidator<PreviewCsvQuery>
    {
        public PreviewCsvQueryValidator()
        {
            RuleFor(x => x.Delimiter).IsInEnum().When(x => x.Delimiter is not null);
            RuleFor(x => x.FileName).MaximumLength(255).WithMessage("The file name can be at most 255 characters.");
        }
    }
}

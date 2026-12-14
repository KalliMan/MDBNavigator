using FluentValidation;
using MDBNavigator.Workbench.Domain;

namespace MDBNavigator.Workbench.Application.SavedQueries
{
    // The name's length is checked on the trimmed value: the handlers store the trimmed name, so this is what ends up in
    // the column. The text is stored as sent, so its length is checked as sent.
    public class SavedQueryInputValidator : AbstractValidator<SavedQueryInput>
    {
        public SavedQueryInputValidator()
        {
            RuleFor(x => x.Name).Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Name is required.");
            RuleFor(x => x.Name).Must(n => n.Trim().Length <= SavedQueryLimits.NameMaxLength)
                .When(x => !string.IsNullOrWhiteSpace(x.Name))
                .WithMessage($"Name must be at most {SavedQueryLimits.NameMaxLength} characters.");

            RuleFor(x => x.Text).Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("Text is required.");
            RuleFor(x => x.Text).Must(t => t.Length <= SavedQueryLimits.TextMaxLength)
                .When(x => !string.IsNullOrWhiteSpace(x.Text))
                .WithMessage($"Text must be at most {SavedQueryLimits.TextMaxLength} characters.");
        }
    }
}

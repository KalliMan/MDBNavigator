using FluentValidation;

namespace MDBNavigator.Workbench.Application.SavedQueries.CreateSavedQuery
{
    public class CreateSavedQueryCommandValidator : AbstractValidator<CreateSavedQueryCommand>
    {
        public CreateSavedQueryCommandValidator()
        {
            RuleFor(x => x.UserId).NotEmpty().WithMessage("UserId is required.");
            RuleFor(x => x.Input).SetValidator(new SavedQueryInputValidator());
        }
    }
}

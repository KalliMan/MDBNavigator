using FluentValidation;

namespace MDBNavigator.Workbench.Application.SavedQueries.UpdateSavedQuery
{
    public class UpdateSavedQueryCommandValidator : AbstractValidator<UpdateSavedQueryCommand>
    {
        public UpdateSavedQueryCommandValidator()
        {
            RuleFor(x => x.UserId).NotEmpty().WithMessage("UserId is required.");
            RuleFor(x => x.Input).SetValidator(new SavedQueryInputValidator());
        }
    }
}

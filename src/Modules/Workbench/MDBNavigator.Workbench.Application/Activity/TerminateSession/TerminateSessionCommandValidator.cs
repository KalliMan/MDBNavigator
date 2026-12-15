using FluentValidation;

namespace MDBNavigator.Workbench.Application.Activity.TerminateSession
{
    public class TerminateSessionCommandValidator : AbstractValidator<TerminateSessionCommand>
    {
        public TerminateSessionCommandValidator()
        {
            RuleFor(x => x.ConnectionId).NotEmpty().WithMessage("ConnectionId is required.");
            // A pid is a positive number; 0 and below can never name a session.
            RuleFor(x => x.Pid).GreaterThan(0).WithMessage("Pid must be greater than zero.");
            RuleFor(x => x.SessionKey).MaximumLength(50).WithMessage("SessionKey is at most 50 characters long.");
        }
    }
}

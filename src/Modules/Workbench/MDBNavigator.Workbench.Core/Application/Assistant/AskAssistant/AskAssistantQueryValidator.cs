using FluentValidation;

namespace MDBNavigator.Workbench.Application.Assistant.AskAssistant
{
    public class AskAssistantQueryValidator : AbstractValidator<AskAssistantQuery>
    {
        public AskAssistantQueryValidator()
        {
            RuleFor(x => x.ConnectionId).NotEmpty().WithMessage("ConnectionId is required.");
            RuleFor(x => x.DatabaseName).NotEmpty().WithMessage("DatabaseName is required.");
            RuleFor(x => x.Task).IsInEnum().WithMessage("Task must be Write, Explain or Fix.");

            // Fields a task doesn't use are ignored.
            When(x => x.Task == AssistantTask.Write, () =>
            {
                RuleFor(x => x.Question).NotEmpty().WithMessage("Question is required.")
                    .MaximumLength(AssistantLimits.QuestionMaxLength)
                    .WithMessage($"Question can be at most {AssistantLimits.QuestionMaxLength} characters.");
            });

            When(x => x.Task is AssistantTask.Explain or AssistantTask.Fix, () =>
            {
                RuleFor(x => x.Sql).NotEmpty().WithMessage("Sql is required.")
                    .MaximumLength(AssistantLimits.SqlMaxLength)
                    .WithMessage($"Sql can be at most {AssistantLimits.SqlMaxLength} characters.");
            });

            When(x => x.Task == AssistantTask.Fix, () =>
            {
                RuleFor(x => x.Error).NotEmpty().WithMessage("Error is required.")
                    .MaximumLength(AssistantLimits.ErrorMaxLength)
                    .WithMessage($"Error can be at most {AssistantLimits.ErrorMaxLength} characters.");
            });
        }
    }
}

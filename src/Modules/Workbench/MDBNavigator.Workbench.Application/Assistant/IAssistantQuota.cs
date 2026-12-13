namespace MDBNavigator.Workbench.Application.Assistant
{
    public interface IAssistantQuota
    {
        // Counts one request against today's (UTC) allowances. TooManyRequestsException (from SharedKernel.Errors),
        // with RetryAfter until the next 00:00 UTC, when one is used up; nothing is counted then.
        void Take(string userId, bool isGuest);

        // Gives one back: no provider answered, so it cost nothing.
        void GiveBack(string userId);
    }
}

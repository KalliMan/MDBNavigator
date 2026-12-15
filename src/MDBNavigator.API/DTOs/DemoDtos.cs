namespace MDBNavigator.API.DTOs
{
    // The invite form. TermsVersion: the version of the demo terms the visitor agreed to (the UI's DEMO_TERMS_VERSION).
    public record DemoJoinRequest(string? InviteCode, string? Name, string? Email, string? TermsVersion);

    // A returning visitor asks for a new link.
    public record DemoSignInLinkRequest(string? Email, string? TermsVersion);

    // The contact form. The message is sent to the owner by email.
    public record DemoContactRequest(string? Name, string? Email, string? Message);

    // Token: from the emailed link (/demo/start?token=...).
    public record DemoStartRequest(string? Token);

    // The demo's last days, newest first (for the admin's account page).
    public record DemoVisitsDto(IReadOnlyList<DemoDayDto> Days);

    // One day in UTC. Visitors is an estimate (DemoVisitCounter).
    public record DemoDayDto(DateOnly Day, int PageOpens, int Visitors, int LinksSent, int DemoStarts);
}

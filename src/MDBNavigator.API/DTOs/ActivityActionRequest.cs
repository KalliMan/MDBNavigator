namespace MDBNavigator.API.DTOs
{
    // The database session to cancel or end: its process id from the server's session list.
    public record ActivityActionRequest
    {
        public required int Pid { get; init; }
        // Its sessionKey from the list, when it has one.
        public string? SessionKey { get; init; }
    }
}

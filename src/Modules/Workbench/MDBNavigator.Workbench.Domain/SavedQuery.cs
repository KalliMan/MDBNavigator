namespace MDBNavigator.Workbench.Domain
{
    // A query text a user keeps under a name. It is not tied to a connection: the same query often fits several servers.
    // OwnerId is the user id from the session key: the account's GUID, or "local" with Auth:Mode None.
    public class SavedQuery
    {
        public Guid Id { get; set; } = Guid.CreateVersion7();
        public required string OwnerId { get; set; }
        public required string Name { get; set; }
        // Trimmed and upper-cased: what makes a name unique for its owner.
        public required string NormalizedName { get; set; }
        public required string Text { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
    }
}

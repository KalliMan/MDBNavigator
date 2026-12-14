namespace MDBNavigator.Workbench.Domain
{
    // A query text a user keeps under a name. It is not tied to a connection: the same query often fits several servers.
    // OwnerId is the user id from the session key: the account's GUID, or "local" with Auth:Mode None.
    // It changes only through its methods, which keep the name trimmed and both values within the limits. The validators
    // give the user a readable 400 first; a check failing here is a bug.
    public class SavedQuery
    {
        // For EF Core, which sets the properties from the row.
        private SavedQuery() { }

        public Guid Id { get; private set; } = Guid.CreateVersion7();
        public string OwnerId { get; private set; } = string.Empty;
        public string Name { get; private set; } = string.Empty;
        // Trimmed and upper-cased: what makes a name unique for its owner.
        public string NormalizedName { get; private set; } = string.Empty;
        // Stored exactly as sent: leading and trailing blank lines are the user's.
        public string Text { get; private set; } = string.Empty;
        public DateTime CreatedAtUtc { get; private set; }
        public DateTime UpdatedAtUtc { get; private set; }

        public static SavedQuery Create(string ownerId, string name, string text, DateTime nowUtc)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

            var query = new SavedQuery { OwnerId = ownerId, CreatedAtUtc = nowUtc };
            query.Update(name, text, nowUtc);
            return query;
        }

        // Both values are checked before either is set, so a refused change leaves the query as it was.
        public void Update(string name, string text, DateTime nowUtc)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            var trimmedName = name.Trim();
            ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmedName.Length, SavedQueryLimits.NameMaxLength, nameof(name));
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(text.Length, SavedQueryLimits.TextMaxLength, nameof(text));

            Name = trimmedName;
            NormalizedName = NormalizeName(trimmedName);
            Text = text;
            UpdatedAtUtc = nowUtc;
        }

        public static string NormalizeName(string name) => name.Trim().ToUpperInvariant();
    }
}

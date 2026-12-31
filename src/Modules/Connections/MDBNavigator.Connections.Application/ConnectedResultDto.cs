namespace MDBNavigator.Connections.Application
{
    public class ConnectedResultDto
    {
        public required string ConnectionId { get; set; }
        public required string ConnectionName { get; set; }
        public required string ServerName { get; set; }
        public int Port { get; set; }
        // By its API name ("PostgreSQL"), as the connect request and the saved connections write it. As the enum it
        // went out as a number, which the UI could not match with the name: the reconnect dialog then opened empty.
        public required string ServerType { get; set; }
        public required string UserName { get; set; }
        public string? DatabaseName { get; set; }
        // The database that was opened, where that isn't DatabaseName. Only Oracle, whose DatabaseName is the service and stays it for a
        // reconnect: here is the schema. Null elsewhere.
        public string? OpenDatabaseName { get; set; }
        // Set when this connection was opened with that saved connection's remembered password: a reconnect may send it
        // again instead of a password. Null for a typed password.
        public Guid? SavedConnectionId { get; set; }
        // What the connection's server type can do beyond connecting and browsing, by DatabaseFeature name. The UI offers only
        // these. PostgreSQL has them all.
        public required IReadOnlyList<string> Features { get; set; }
        // How the connection is encrypted (2.9), as stored: the mode by its API name ("prefer", "mandatory"); the box is
        // false for verify-full and strict, which always check, and true for prefer and require, which never do. Null for SQLite,
        // which has no network: the box then says nothing.
        public required string? Encryption { get; set; }
        public bool TrustServerCertificate { get; set; }
        public string? HostNameInCertificate { get; set; }
    }
}

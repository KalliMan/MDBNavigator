using System.Text;

namespace MDBNavigator.API.DTOs
{
    public record ConnectionSettingsQuery
    {
        public required string ServerType { get; set; }
        public required string ServerName { get; set; }
        public required int Port { get; set; }
        // Empty, with an empty Password: MongoDB without a sign-in.
        public required string UserName { get; set; }

        // The database to open when a request names none: the connect test and the database list. Null: the server's
        // default (PostgreSQL: the database named like the user; MySQL: none), which hosted servers often don't let the user open.
        // MongoDB: also the database the user is looked up in; null: "admin".
        public string? DatabaseName { get; set; }

        public required string Password { get; set; }

        // With an empty Password: use this saved connection's remembered password (same server and user only).
        public Guid? SavedConnectionId { get; set; }

        // How the connection is encrypted (2.9), by the names of the server type's own tools: "prefer", "require",
        // "verify-full" (PostgreSQL, MySQL and MariaDB, MongoDB) or "mandatory", "strict" (MS SQL Server). All three optional: missing means the
        // server type's default (EncryptionRequest). TrustServerCertificate counts only for "mandatory"; HostNameInCertificate
        // only when the certificate is checked.
        public string? Encryption { get; set; }
        public bool? TrustServerCertificate { get; set; }
        public string? HostNameInCertificate { get; set; }

        // Keeps the password out of ToString() (logs, exception messages, debugger output).
        protected virtual bool PrintMembers(StringBuilder builder)
        {
            builder.Append($"ServerType = {ServerType}, ServerName = {ServerName}, Port = {Port}, UserName = {UserName}, DatabaseName = {DatabaseName}, Password = ***, SavedConnectionId = {SavedConnectionId}, Encryption = {Encryption}, TrustServerCertificate = {TrustServerCertificate}, HostNameInCertificate = {HostNameInCertificate}");
            return true;
        }
    }
}

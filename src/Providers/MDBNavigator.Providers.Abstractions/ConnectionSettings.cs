using System.Text;

namespace MDBNavigator.Providers.Abstractions
{
    public record ConnectionSettings
    {
        public required ServerType ServerType { get; set; }
        // Empty for a server type without a network (ServerTypes.UsesNetwork), as are the user and the password; the port is then 0.
        public required string ServerName { get; set; }
        public int Port { get; set; }
        // Empty, with an empty password: no sign-in, where the server type allows that (ServerTypes.SignInIsOptional).
        public required string UserName { get; set; }

        // The database to open when a request names none: the connect test and the database list. Null: the server's
        // default (PostgreSQL: the database named like the user; SQL Server: the login's default database; MySQL: no
        // database, which is allowed there), which hosted servers often don't let the user open. For MongoDB it is also the database the
        // user is looked up in, "admin" when null. For Oracle it is not a database but the name of the service, and needed
        // (ServerTypes.DatabaseIsService): a request without a database then opens the user's own schema.
        public string? DatabaseName { get; set; }

        public required string Password { get; set; }

        // Null: the server type's default (ConnectionEncryption.DefaultFor). Providers and DTOs read EffectiveEncryption.
        public ConnectionEncryption? Encryption { get; set; }

        // Whoever uses this connection may only read: a guest of the public demo (Connections' IConnectionAccess). MongoDB's provider refuses
        // every command that writes then, before it sends anything. The others leave that to the database, whose user has no right to
        // write: FerretDB, which the demo shows, has no such users.
        public bool IsReadOnly { get; set; }

        public ConnectionEncryption EffectiveEncryption => Encryption ?? ConnectionEncryption.DefaultFor(ServerType);

        // No user where none is needed.
        public bool IsWithoutSignIn => ServerTypes.SignInIsOptional(ServerType) && string.IsNullOrEmpty(UserName);

        // Keeps the password out of ToString() (logs, exception messages, debugger output).
        protected virtual bool PrintMembers(StringBuilder builder)
        {
            builder.Append($"ServerType = {ServerType}, ServerName = {ServerName}, Port = {Port}, UserName = {UserName}, DatabaseName = {DatabaseName}, Password = ***, Encryption = {Encryption}, IsReadOnly = {IsReadOnly}");
            return true;
        }
    }
}

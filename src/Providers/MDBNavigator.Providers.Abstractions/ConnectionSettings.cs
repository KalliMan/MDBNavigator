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
        // user is looked up in, "admin" when null.
        public string? DatabaseName { get; set; }

        public required string Password { get; set; }

        // Null: the server type's default (ConnectionEncryption.DefaultFor). Providers and DTOs read EffectiveEncryption.
        public ConnectionEncryption? Encryption { get; set; }

        public ConnectionEncryption EffectiveEncryption => Encryption ?? ConnectionEncryption.DefaultFor(ServerType);

        // No user where none is needed.
        public bool IsWithoutSignIn => ServerTypes.SignInIsOptional(ServerType) && string.IsNullOrEmpty(UserName);

        // Keeps the password out of ToString() (logs, exception messages, debugger output).
        protected virtual bool PrintMembers(StringBuilder builder)
        {
            builder.Append($"ServerType = {ServerType}, ServerName = {ServerName}, Port = {Port}, UserName = {UserName}, DatabaseName = {DatabaseName}, Password = ***, Encryption = {Encryption}");
            return true;
        }
    }
}

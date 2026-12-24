using System.Text;

namespace MDBNavigator.Providers.Abstractions
{
    public record ConnectionSettings
    {
        public required ServerType ServerType { get; set; }
        // Empty for a server type without a network (ServerTypes.UsesNetwork), as are the user and the password; the port is then 0.
        public required string ServerName { get; set; }
        public int Port { get; set; }
        public required string UserName { get; set; }

        // The database to open when a request names none: the connect test and the database list. Null: the server's
        // default (PostgreSQL: the database named like the user; SQL Server: the login's default database; MySQL: no
        // database, which is allowed there), which hosted servers often don't let the user open.
        public string? DatabaseName { get; set; }

        public required string Password { get; set; }

        // Null: the server type's default (ConnectionEncryption.DefaultFor). Providers and DTOs read EffectiveEncryption.
        public ConnectionEncryption? Encryption { get; set; }

        public ConnectionEncryption EffectiveEncryption => Encryption ?? ConnectionEncryption.DefaultFor(ServerType);

        // Keeps the password out of ToString() (logs, exception messages, debugger output).
        protected virtual bool PrintMembers(StringBuilder builder)
        {
            builder.Append($"ServerType = {ServerType}, ServerName = {ServerName}, Port = {Port}, UserName = {UserName}, DatabaseName = {DatabaseName}, Password = ***, Encryption = {Encryption}");
            return true;
        }
    }
}

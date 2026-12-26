using MDBNavigator.Providers.Abstractions;
using System.Text.RegularExpressions;

namespace MDBNavigator.Connections.Domain
{
    // A connection a user keeps for later: everything needed to connect, and optionally the password (encrypted, 1.2c).
    // OwnerId is the user id from the session key: the account's GUID, or "local" with Auth:Mode None.
    // It changes only through its methods, which keep the values trimmed and valid and forget a remembered password when
    // the server, login or encryption changes. The validators give the user a readable 400 first; a check failing here is a bug.
    public class SavedConnection
    {
        private static readonly Regex HexColorPattern = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);

        // For EF Core, which sets the properties from the row.
        private SavedConnection() { }

        public Guid Id { get; private set; } = Guid.CreateVersion7();
        public string OwnerId { get; private set; } = string.Empty;

        public string Name { get; private set; } = string.Empty;
        // Name.Trim().ToUpperInvariant(): names are unique per owner ignoring case (like Identity's NormalizedEmail).
        public string NormalizedName { get; private set; } = string.Empty;

        public ServerType ServerType { get; private set; }
        public string ServerName { get; private set; } = string.Empty;
        public int Port { get; private set; }
        // Optional: opened on connect when a request names no database.
        public string? DatabaseName { get; private set; }
        // Empty for a server used without a sign-in (ServerTypes.SignInIsOptional).
        public string UserName { get; private set; } = string.Empty;
        // "#rrggbb" in lower case, or null: the UI then picks a color from the server's address.
        public string? Color { get; private set; }
        // The remembered password, encrypted by the Application layer's ISavedPasswordProtector; null when none is
        // remembered. Never leaves the server: the DTO only says whether there is one.
        public byte[]? ProtectedPassword { get; private set; }

        // How the connection is encrypted (2.9), kept as three columns; Encryption puts them together.
        public EncryptionMode EncryptionMode { get; private set; }
        public bool TrustServerCertificate { get; private set; }
        public string? HostNameInCertificate { get; private set; }
        public ConnectionEncryption Encryption => ConnectionEncryption.Create(EncryptionMode, TrustServerCertificate, HostNameInCertificate);

        public DateTime CreatedAtUtc { get; private set; }
        public DateTime UpdatedAtUtc { get; private set; }

        // The Id exists from here on (Guid.CreateVersion7()), so a password can be encrypted for this row before it is stored.
        public static SavedConnection Create(string ownerId, SavedConnectionDetails details, DateTime nowUtc)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
            var normalized = Normalize(details);

            var connection = new SavedConnection { OwnerId = ownerId, CreatedAtUtc = nowUtc };
            connection.Set(normalized, nowUtc);
            return connection;
        }

        // A remembered password belongs to the server and login it was typed for: changing the server type, the host,
        // the port or the user name forgets it. Otherwise a stolen session could point a saved entry at its own server
        // and have the app send it the password. So does a weaker encryption choice (no check, or less encryption, or
        // another certificate name): otherwise it could switch the check off and have the app send the password to
        // someone in between.
        public void Update(SavedConnectionDetails details, DateTime nowUtc)
        {
            var normalized = Normalize(details);
            var sameTarget = IsSameTarget(normalized.ServerType, normalized.ServerName, normalized.Port, normalized.UserName);
            // Before Set, which replaces it.
            var weaker = normalized.Encryption!.IsWeakerThan(Encryption);

            Set(normalized, nowUtc);
            if (!sameTarget || weaker)
            {
                ProtectedPassword = null;
            }
        }

        public void RememberPassword(byte[] protectedPassword, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(protectedPassword);
            if (protectedPassword.Length == 0)
            {
                throw new ArgumentException("The protected password is empty.", nameof(protectedPassword));
            }
            if (UserName.Length == 0)
            {
                throw new ArgumentException("A connection without a user has no password.", nameof(protectedPassword));
            }

            ProtectedPassword = protectedPassword;
            UpdatedAtUtc = nowUtc;
        }

        public void ForgetPassword(DateTime nowUtc)
        {
            ProtectedPassword = null;
            UpdatedAtUtc = nowUtc;
        }

        // Whether a connection to these settings may use the remembered password (on connect, the only time it is sent).
        // Host names ignore case, as DNS does. User names don't: PostgreSQL's are case-sensitive. The database is not part
        // of it: same server, same login.
        public bool IsSameTarget(ServerType serverType, string serverName, int port, string userName)
            => ServerType == serverType
               && string.Equals(ServerName, serverName.Trim(), StringComparison.OrdinalIgnoreCase)
               && Port == port
               && string.Equals(UserName, userName.Trim(), StringComparison.Ordinal);

        // Whether a connection to these settings may use the remembered password: the same target (IsSameTarget) and an
        // encryption that is not weaker than the one the password was saved with.
        public bool MayUsePassword(ServerType serverType, string serverName, int port, string userName, ConnectionEncryption encryption)
            => IsSameTarget(serverType, serverName, port, userName) && !encryption.IsWeakerThan(Encryption);

        public static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

        public static bool IsHexColor(string value) => HexColorPattern.IsMatch(value);

        // Every value checked and trimmed before any is set, so a refused change leaves the entity as it was. Empty
        // optional values become null, the color lower case.
        private static SavedConnectionDetails Normalize(SavedConnectionDetails details)
        {
            ArgumentNullException.ThrowIfNull(details);

            var name = Required(details.Name, SavedConnectionLimits.NameMaxLength, nameof(details.Name));
            if (details.ServerType == ServerType.None)
            {
                throw new ArgumentException("The server type is missing.", nameof(details));
            }
            // A saved connection is a server and a login: SQLite has neither (docs/specs/sqlite.md, decision 11).
            if (!ServerTypes.UsesNetwork(details.ServerType))
            {
                throw new ArgumentException($"A {ServerTypes.NameOf(details.ServerType)} connection can't be saved.", nameof(details));
            }
            var serverName = Required(details.ServerName, SavedConnectionLimits.ServerNameMaxLength, nameof(details.ServerName));
            ArgumentOutOfRangeException.ThrowIfLessThan(details.Port, 1, nameof(details.Port));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(details.Port, 65535, nameof(details.Port));
            var databaseName = Optional(details.DatabaseName, SavedConnectionLimits.DatabaseNameMaxLength, nameof(details.DatabaseName));
            var userName = ServerTypes.SignInIsOptional(details.ServerType) && string.IsNullOrWhiteSpace(details.UserName) ? string.Empty
                : Required(details.UserName, SavedConnectionLimits.UserNameMaxLength, nameof(details.UserName));
            var color = string.IsNullOrWhiteSpace(details.Color) ? null : details.Color.Trim().ToLowerInvariant();
            if (color is not null && !IsHexColor(color))
            {
                throw new ArgumentException("The color must look like #16a34a.", nameof(details));
            }

            var encryption = details.Encryption ?? ConnectionEncryption.DefaultFor(details.ServerType);
            if (encryption.ProblemFor(details.ServerType) is { } problem)
            {
                throw new ArgumentException(problem, nameof(details));
            }

            return new SavedConnectionDetails(name, details.ServerType, serverName, details.Port, databaseName, userName, color, encryption);
        }

        private void Set(SavedConnectionDetails normalized, DateTime nowUtc)
        {
            Name = normalized.Name;
            NormalizedName = NormalizeName(normalized.Name);
            ServerType = normalized.ServerType;
            ServerName = normalized.ServerName;
            Port = normalized.Port;
            DatabaseName = normalized.DatabaseName;
            UserName = normalized.UserName;
            Color = normalized.Color;
            EncryptionMode = normalized.Encryption!.Mode;
            TrustServerCertificate = normalized.Encryption.TrustServerCertificate;
            HostNameInCertificate = normalized.Encryption.HostNameInCertificate;
            UpdatedAtUtc = nowUtc;
        }

        private static string Required(string? value, int maxLength, string paramName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
            var trimmed = value.Trim();
            ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, maxLength, paramName);
            return trimmed;
        }

        private static string? Optional(string? value, int maxLength, string paramName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }
            var trimmed = value.Trim();
            ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, maxLength, paramName);
            return trimmed;
        }
    }
}

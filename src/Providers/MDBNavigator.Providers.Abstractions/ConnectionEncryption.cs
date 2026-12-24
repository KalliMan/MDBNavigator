namespace MDBNavigator.Providers.Abstractions
{
    // How a connection is encrypted and whether the server's certificate is checked. A sealed record with get-only
    // properties and a private constructor, so a value that breaks the rules can't be built with `new` or `with`.
    public sealed record ConnectionEncryption
    {
        // The longest host name a certificate can hold (DNS: 253 characters).
        public const int HostNameMaxLength = 253;

        private ConnectionEncryption(EncryptionMode mode, bool trustServerCertificate, string? hostNameInCertificate)
        {
            Mode = mode;
            TrustServerCertificate = trustServerCertificate;
            HostNameInCertificate = hostNameInCertificate;
        }

        public EncryptionMode Mode { get; }

        // True: the certificate is not checked.
        public bool TrustServerCertificate { get; }

        // The name the certificate must be for. Null: the host's own name.
        public string? HostNameInCertificate { get; }

        public bool ChecksCertificate => !TrustServerCertificate;

        // What a connection gets when nothing is chosen: as before 2.9, encrypted and not checked. None for a server type without a
        // network (SQLite), where it is the only one that fits.
        public static ConnectionEncryption DefaultFor(ServerType serverType)
            => Create(!ServerTypes.UsesNetwork(serverType) ? EncryptionMode.None
                : serverType == ServerType.MSSQLServer ? EncryptionMode.Mandatory : EncryptionMode.Prefer, true, null);

        // The values only some modes use are dropped for the others, so the same choice is always the same value:
        //   Prefer, Require: trusting, no name.   VerifyFull: checking, no name.
        //   Mandatory: trust as given; the name (trimmed) only when checking.   Strict: checking, the name (trimmed).
        //   None: trusting, no name.
        // A blank name is no name.
        public static ConnectionEncryption Create(EncryptionMode mode, bool trustServerCertificate, string? hostNameInCertificate)
        {
            var name = string.IsNullOrWhiteSpace(hostNameInCertificate) ? null : hostNameInCertificate.Trim();
            return mode switch
            {
                EncryptionMode.VerifyFull => new(mode, false, null),
                EncryptionMode.Mandatory => trustServerCertificate ? new(mode, true, null) : new(mode, false, name),
                EncryptionMode.Strict => new(mode, false, name),
                _ => new(mode, true, null)
            };
        }

        // Null when it fits the server type; otherwise the message for the user.
        public string? ProblemFor(ServerType serverType)
        {
            if (serverType == ServerType.None)
            {
                // The server type has its own message.
                return null;
            }
            if (!ServerTypes.UsesNetwork(serverType))
            {
                return Mode == EncryptionMode.None ? null : $"A {ServerTypes.NameOf(serverType)} connection has no encryption.";
            }
            var isSqlServer = serverType == ServerType.MSSQLServer;
            var fits = isSqlServer
                ? Mode is EncryptionMode.Mandatory or EncryptionMode.Strict
                : Mode is EncryptionMode.Prefer or EncryptionMode.Require or EncryptionMode.VerifyFull;
            if (!fits)
            {
                return isSqlServer ? "Encryption must be mandatory or strict." : "Encryption must be prefer, require or verify-full.";
            }
            if (HostNameInCertificate is { } name && (name.Length > HostNameMaxLength || !name.All(IsHostNameCharacter)))
            {
                return "The certificate name may contain only letters, digits, '.', '-' and '_' (at most 253 characters).";
            }
            return null;
        }

        private static bool IsHostNameCharacter(char c)
            => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_';

        // Unchecked after checked, or less encryption: Prefer = 0; Require, trusting Mandatory = 1; VerifyFull, checking
        // Mandatory and Strict = 2. Also "weaker": both check, but for another HostNameInCertificate, because the check
        // then vouches for another server.
        public bool IsWeakerThan(ConnectionEncryption other)
        {
            var mine = Strength;
            var theirs = other.Strength;
            if (mine != theirs)
            {
                return mine < theirs;
            }
            return ChecksCertificate && other.ChecksCertificate
                && !string.Equals(HostNameInCertificate, other.HostNameInCertificate, StringComparison.OrdinalIgnoreCase);
        }

        private int Strength => ChecksCertificate ? 2 : Mode is EncryptionMode.Require or EncryptionMode.Mandatory ? 1 : 0;

        // The host as a certificate writes it: trimmed, without the trailing dot.
        public static string CertificateNameOf(string serverName) => serverName.Trim().TrimEnd('.');
    }
}

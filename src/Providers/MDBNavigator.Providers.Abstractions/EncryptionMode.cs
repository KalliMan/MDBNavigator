namespace MDBNavigator.Providers.Abstractions
{
    // How a connection is encrypted, in the words of each server type's own tools (pgAdmin's SSL mode, SSMS's Encryption).
    public enum EncryptionMode
    {
        // An unknown name in a request: refused by the validators, as ServerType.None. For SQLite, which has no network, the only
        // mode there is.
        None,
        Prefer, Require, VerifyFull,   // PostgreSQL, MySQL and MariaDB
        Mandatory, Strict              // MS SQL Server
    }

    // Maps the names used by the API/UI ("prefer", "verify-full") to EncryptionMode, as ServerTypes does for server types.
    public static class EncryptionModes
    {
        private static readonly IReadOnlyDictionary<string, EncryptionMode> ByName = new Dictionary<string, EncryptionMode>
        {
            { "prefer", EncryptionMode.Prefer },
            { "require", EncryptionMode.Require },
            { "verify-full", EncryptionMode.VerifyFull },
            { "mandatory", EncryptionMode.Mandatory },
            { "strict", EncryptionMode.Strict }
        };

        // Exact, lower case: anything else is false (and None).
        public static bool TryParse(string? name, out EncryptionMode mode)
        {
            if (name is not null && ByName.TryGetValue(name, out mode))
            {
                return true;
            }
            mode = EncryptionMode.None;
            return false;
        }

        // The API/UI name of a mode; the enum name for None.
        public static string NameOf(EncryptionMode mode)
            => ByName.FirstOrDefault(pair => pair.Value == mode).Key ?? mode.ToString();
    }
}

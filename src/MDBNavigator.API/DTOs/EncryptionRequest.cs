using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.API.DTOs
{
    // The three optional encryption fields of connect, reconnect and the saved connections' bodies (2.9), turned into the
    // value the rest of the app uses. A missing or null field means its default, so a client that sends none behaves as before.
    public static class EncryptionRequest
    {
        // A null or blank encryption is the server type's default mode; an unknown name becomes EncryptionMode.None, which the
        // validators refuse (as an unknown server type becomes ServerType.None). Create then drops what the mode doesn't use
        // (trustServerCertificate for strict, PostgreSQL and MySQL, the name unless the certificate is checked).
        public static ConnectionEncryption ToEncryption(ServerType serverType, string? encryption, bool? trustServerCertificate, string? hostNameInCertificate)
        {
            // SQLite has no encryption, and EncryptionMode.None is right for it. So an unknown name, or one of the other two fields
            // alone, must not become None there: any other mode is refused.
            if (!ServerTypes.UsesNetwork(serverType)
                && (!string.IsNullOrWhiteSpace(encryption) || trustServerCertificate is not null || !string.IsNullOrWhiteSpace(hostNameInCertificate)))
            {
                return ConnectionEncryption.Create(EncryptionMode.Prefer, true, null);
            }

            var mode = string.IsNullOrWhiteSpace(encryption) ? ConnectionEncryption.DefaultFor(serverType).Mode
                : EncryptionModes.TryParse(encryption, out var parsed) ? parsed
                : EncryptionMode.None;
            return ConnectionEncryption.Create(mode, trustServerCertificate ?? true, hostNameInCertificate);
        }
    }
}

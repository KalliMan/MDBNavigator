// How a connection is encrypted and whether the server's certificate is checked. Kept in sync with EncryptionMode.cs and
// ConnectionEncryption.cs (the names, the rules and IsWeakerThan). The words are those of the users' own tools: pgAdmin's
// SSL mode for PostgreSQL, MySQL's own --ssl-mode names for MySQL and MariaDB, SSMS's Encryption for SQL Server (what each option says: models/connect/sqlDialect.ts).
export type EncryptionMode = 'prefer' | 'require' | 'verify-full' | 'mandatory' | 'strict';

export interface ConnectionEncryption {
  encryption: EncryptionMode;
  // true: the server's certificate is not checked. Only "mandatory" lets the user choose; the others fix it.
  trustServerCertificate: boolean;
  // The name the certificate must be for, when it isn't the host. null: the host's own name.
  hostNameInCertificate: string | null;
}

// The longest host name a certificate can hold (DNS: 253 characters).
export const HOST_NAME_IN_CERTIFICATE_MAX_LENGTH = 253;

// Letters, digits, '.', '-' and '_' only, as ConnectionEncryption.ProblemFor on the server.
export function isHostName(value: string): boolean {
  return /^[A-Za-z0-9._-]{1,253}$/.test(value);
}

// The server's message for a name that isn't one: the user sees one wording.
export const HOST_NAME_IN_CERTIFICATE_PROBLEM =
  "The certificate name may contain only letters, digits, '.', '-' and '_' (at most 253 characters).";

export function checksCertificate(e: ConnectionEncryption): boolean {
  return !e.trustServerCertificate;
}

// 0: encrypted only if the server offers it; 1: always encrypted, certificate not checked; 2: certificate checked.
function strength(e: ConnectionEncryption): number {
  if (checksCertificate(e)) {
    return 2;
  }
  return e.encryption === 'require' || e.encryption === 'mandatory' ? 1 : 0;
}

// As ConnectionEncryption.IsWeakerThan: less encryption or an unchecked certificate after a checked one, or both check
// but for another name (the check then vouches for another server). A remembered password is not used with a weaker
// choice, so the app never sends it where the old choice would have refused.
export function isWeakerThan(e: ConnectionEncryption, other: ConnectionEncryption): boolean {
  const mine = strength(e);
  const theirs = strength(other);
  if (mine !== theirs) {
    return mine < theirs;
  }
  return checksCertificate(e) && checksCertificate(other)
    && (e.hostNameInCertificate ?? '').toLowerCase() !== (other.hostNameInCertificate ?? '').toLowerCase();
}

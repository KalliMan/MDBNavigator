import { ConnectedResult } from '../../models/connect/connectedResult';
import { ConnectionBase } from '../../models/connect/connectionBase';
import { ConnectionSettings } from '../../models/connect/connectionSettings';
import {
  ConnectionEncryption, EncryptionMode, HOST_NAME_IN_CERTIFICATE_PROBLEM, isHostName, isWeakerThan,
} from '../../models/connect/encryption';
import { SavedConnection, SavedConnectionInput } from '../../models/connect/savedConnection';
import { SAVED_CONNECTION_NAME_MAX_LENGTH, SAVED_CONNECTIONS_MAX } from '../../models/connect/savedConnectionLimits';
import { databaseIsService, isSignInOptional, sqlDialect, usesNetwork } from '../../models/connect/sqlDialect';
import { ServerType, serverTypeText } from '../../types/serverTypeOptions';
import { ConnectionDisplay } from '../../contexts/databaseServerConnect/DatabaseServerConnectActionTypes';

// What the dialog edits. Same fields as a saved connection plus the password; port as typed.
export interface ConnectForm {
  name: string;
  serverType: ServerType;
  serverName: string;
  port: number;
  databaseName: string;
  userName: string;
  password: string;
  color: string | null;
  // "Remember password": applies only when the connection is saved.
  rememberPassword: boolean;
  // How the connection is encrypted (models/connect/encryption.ts). trustServerCertificate only counts for "mandatory"
  // and hostNameInCertificate (empty: the host above) only where the certificate is checked by name: see encryptionOf.
  encryption: EncryptionMode;
  trustServerCertificate: boolean;
  hostNameInCertificate: string;
}

// "New connection": dev defaults from .env.development.local, as today, and empty name, database and color.
export function newConnectForm(): ConnectForm {
  const serverType = ServerType.PostgreSQL;
  return {
    name: '',
    serverType,
    // Dev-only defaults from .env.development.local; production builds always start empty.
    serverName: import.meta.env.DEV ? import.meta.env.VITE_DEV_DB_SERVER ?? '' : '',
    port: import.meta.env.DEV && import.meta.env.VITE_DEV_DB_PORT ? Number(import.meta.env.VITE_DEV_DB_PORT) : sqlDialect(serverType).defaultPort,
    databaseName: '',
    userName: import.meta.env.DEV ? import.meta.env.VITE_DEV_DB_USER ?? '' : '',
    password: import.meta.env.DEV ? import.meta.env.VITE_DEV_DB_PASSWORD ?? '' : '',
    color: null,
    rememberPassword: false,
    // As before 2.9: the server type's default, not checking.
    encryption: sqlDialect(serverType).encryption.defaultMode,
    trustServerCertificate: true,
    hostNameInCertificate: '',
  };
}

// A saved entry in the form; password empty (typed each time, or the remembered one is used by id).
export function formFromSaved(saved: SavedConnection): ConnectForm {
  return {
    name: saved.name,
    serverType: saved.serverType,
    serverName: saved.serverName,
    port: saved.port,
    databaseName: saved.databaseName ?? '',
    userName: saved.userName,
    password: '',
    color: saved.color,
    rememberPassword: saved.hasPassword,
    encryption: saved.encryption,
    trustServerCertificate: saved.trustServerCertificate,
    hostNameInCertificate: saved.hostNameInCertificate ?? '',
  };
}

// The reconnect dialog: everything from the open connection, password empty.
export function formFromConnected(connected: ConnectedResult): ConnectForm {
  return {
    name: '',
    serverType: connected.serverType,
    serverName: connected.serverName,
    port: connected.port ?? sqlDialect(connected.serverType).defaultPort,
    databaseName: connected.databaseName ?? '',
    userName: connected.userName,
    password: '',
    color: null,
    rememberPassword: false,
    encryption: connected.encryption,
    trustServerCertificate: connected.trustServerCertificate,
    hostNameInCertificate: connected.hostNameInCertificate ?? '',
  };
}

// Whether the form is for a server on a network. For SQLite it isn't: nothing to fill in, nothing to save.
export function hasServerFields(form: ConnectForm): boolean {
  return usesNetwork(sqlDialect(form.serverType));
}

// Whether the form connects without a sign-in: a server type that allows that, and no user.
export function isWithoutSignIn(form: ConnectForm): boolean {
  return isSignInOptional(sqlDialect(form.serverType)) && !form.userName.trim();
}

const emptyToNull = (value: string): string | null => value.trim() || null;

// What the connection is called unless the user types another name: the same server:port the API calls it.
// Empty while there is no server name yet. SQLite's is always "SQLite".
export function defaultName(form: ConnectForm): string {
  if (!hasServerFields(form)) {
    return serverTypeText(form.serverType);
  }
  const server = form.serverName.trim();
  return server ? `${server}:${form.port}` : '';
}

// The form with its name set to the default: the dialog pre-fills the Name field with it, so the user can edit it.
export function withDefaultName(form: ConnectForm): ConnectForm {
  return { ...form, name: defaultName(form) };
}

// The name in the field, or the default when the user cleared it.
function effectiveName(form: ConnectForm): string {
  return form.name.trim() || defaultName(form);
}

// Mirrors RememberedPassword.SameTarget on the server: a remembered password is used, and kept, only for the server
// and user it was typed for. Host names ignore case; user names don't (PostgreSQL's are case-sensitive; SQL Server's
// usually aren't, but asking for the password again is the safe side).
// How it is encrypted is not part of the target (a weaker choice is compared apart: see rememberedPasswordId).
export function sameTarget(form: ConnectForm, target: Omit<ConnectionBase, keyof ConnectionEncryption>): boolean {
  return form.serverType === target.serverType
    && form.serverName.trim().toLowerCase() === target.serverName.trim().toLowerCase()
    && form.port === (target.port ?? sqlDialect(target.serverType).defaultPort)
    && form.userName.trim() === target.userName.trim();
}

// Whether the form asks for a certificate name: where the certificate is checked and the server type lets a name be given
// (not verify-full, which always uses the host). The dialog shows the field only then.
export function takesCertificateName(form: ConnectForm): boolean {
  return form.encryption === 'strict' || (form.encryption === 'mandatory' && !form.trustServerCertificate);
}

// The encryption a connect or save sends, and what is compared with a saved one: the form's three fields cleaned as the
// server's ConnectionEncryption.Create does, so the same choice is always the same value. A box ticked under "mandatory"
// stays ticked in the form when the user switches to Strict and back; it must not leak into what is sent.
export function encryptionOf(form: ConnectForm): ConnectionEncryption {
  const trustServerCertificate = form.encryption === 'mandatory' ? form.trustServerCertificate
    : form.encryption === 'prefer' || form.encryption === 'require';
  return {
    encryption: form.encryption,
    trustServerCertificate,
    hostNameInCertificate: takesCertificateName(form) ? emptyToNull(form.hostNameInCertificate) : null,
  };
}

// The dialog's server type changes. The port follows the new type's default port when the field is empty (0) or still
// holds the old type's default port; a port the user typed stays. Including `port` makes the dialog's
// default name follow it too. The encryption goes back to the new type's default: the old type's modes mean nothing there.
export function serverTypeChanges(form: ConnectForm, serverType: ServerType): Partial<ConnectForm> {
  const followsDefault = form.port === 0 || form.port === sqlDialect(form.serverType).defaultPort;
  const encryption = { encryption: sqlDialect(serverType).encryption.defaultMode, trustServerCertificate: true, hostNameInCertificate: '' };
  // A database's name is no service's, nor the other way round.
  const database = databaseIsService(sqlDialect(form.serverType)) === databaseIsService(sqlDialect(serverType)) ? {} : { databaseName: '' };
  return followsDefault ? { serverType, port: sqlDialect(serverType).defaultPort, ...database, ...encryption } : { serverType, ...database, ...encryption };
}

// The saved connection whose remembered password a connect with an empty password field would use, or null when the
// password must be typed. Reconnect: the id the open connection came with. Connect: the selected entry, if it has one.
// Not with a weaker encryption than the one it was remembered with (as the server's MayUsePassword): otherwise someone
// with the session could switch the check off and have the password sent to a server in between.
export function rememberedPasswordId(form: ConnectForm, selected: SavedConnection | null, reconnecting: ConnectedResult | null): string | null {
  const encryption = encryptionOf(form);
  if (reconnecting) {
    return reconnecting.savedConnectionId && sameTarget(form, reconnecting) && !isWeakerThan(encryption, reconnecting)
      ? reconnecting.savedConnectionId : null;
  }
  return selected?.hasPassword && sameTarget(form, selected) && !isWeakerThan(encryption, selected) ? selected.id : null;
}

// What connect/reconnect send: databaseName trimmed, empty -> null; serverName and userName as typed (the server
// trims nothing today; keep it so).
// rememberedId: from rememberedPasswordId; sent only when the password field is empty.
// SQLite: nothing but the server type, whatever another type left in the hidden fields. The API refuses the rest.
export function toConnectionSettings(form: ConnectForm, rememberedId: string | null): ConnectionSettings {
  if (!hasServerFields(form)) {
    return { serverType: form.serverType, serverName: '', port: 0, userName: '', password: '', databaseName: null, savedConnectionId: null };
  }
  return {
    serverType: form.serverType,
    serverName: form.serverName,
    port: form.port,
    // Spaces alone are no user, where none is needed.
    userName: isWithoutSignIn(form) ? '' : form.userName,
    password: form.password,
    databaseName: emptyToNull(form.databaseName),
    ...encryptionOf(form),
    // A typed password always wins.
    savedConnectionId: form.password ? null : rememberedId,
  };
}

// What reopens a connection that the server no longer has without asking the user anything, or null when a password must be
// typed: with a remembered password (the server uses it again, by the saved connection's id), and always for SQLite and for a
// connection without a sign-in.
export function silentReconnectSettings(connected: ConnectedResult): ConnectionSettings | null {
  const form = formFromConnected(connected);
  const rememberedId = connected.savedConnectionId ?? null;
  return rememberedId || !hasServerFields(form) || isWithoutSignIn(form) ? toConnectionSettings(form, rememberedId) : null;
}

// What POST/PUT send: name, serverName, userName and databaseName trimmed; empty database -> null.
// remember: the "Remember password" box applies (it is ticked and the connection is being saved).
// Built field by field, never by spreading the form: the password goes only into a request that remembers it.
export function toSavedInput(form: ConnectForm, remember: boolean): SavedConnectionInput {
  // A box left ticked while the user was cleared: there is no password then.
  const remembers = remember && !isWithoutSignIn(form);
  return {
    name: effectiveName(form),
    serverType: form.serverType,
    serverName: form.serverName.trim(),
    port: form.port,
    databaseName: emptyToNull(form.databaseName),
    userName: form.userName.trim(),
    color: form.color,
    ...encryptionOf(form),
    rememberPassword: remembers,
    password: remembers && form.password ? form.password : null,
  };
}

// SQLite has no Name and Color fields: what another type left in them isn't its own.
export function toDisplay(form: ConnectForm): ConnectionDisplay {
  if (!hasServerFields(form)) {
    return { name: defaultName(form), color: null };
  }
  return { name: effectiveName(form), color: form.color };
}

// What is wrong with the form, by field, so the dialog can show each message next to its field. Empty: fine.
// `save` is a problem with saving that no field owns (a full list). The name is checked only when saving.
export type FormErrors = Partial<Record<'name' | 'serverName' | 'port' | 'databaseName' | 'userName' | 'password' | 'hostNameInCertificate' | 'save', string>>;

// What a service name may hold. Keep the characters and both messages in sync with ServiceName.cs on the server.
const SERVICE_NAME = /^[A-Za-z0-9._$#-]+$/;

// selectedId: the entry being changed (it may keep its own name), null for a new one.
// passwordOptional: a remembered password will be used when the field is left empty (see rememberedPasswordId).
// The name, port and list messages are the server's own, so the user sees one wording.
export function formErrors(form: ConnectForm, saved: SavedConnection[], selectedId: string | null, saving: boolean,
  passwordOptional: boolean): FormErrors {
  const errors: FormErrors = {};
  if (!hasServerFields(form)) {
    return errors;
  }

  if (!form.serverName.trim()) {
    errors.serverName = 'Host is required.';
  }
  if (!Number.isInteger(form.port) || form.port < 1 || form.port > 65535) {
    errors.port = 'Port must be between 1 and 65535.';
  }
  if (databaseIsService(sqlDialect(form.serverType))) {
    const service = form.databaseName.trim();
    if (!service) {
      errors.databaseName = 'Service name is required.';
    } else if (!SERVICE_NAME.test(service)) {
      errors.databaseName = "The service name may contain only letters, digits, '.', '_', '-', '$' and '#'.";
    }
  }
  if (isWithoutSignIn(form)) {
    if (form.password) {
      errors.userName = 'A password needs a user name.';
    }
  } else if (!form.userName.trim()) {
    errors.userName = 'User is required.';
  }
  if (!form.password && !passwordOptional && !isWithoutSignIn(form)) {
    errors.password = 'Password is required.';
  }
  // Only a name that is sent is checked: a leftover in a hidden field is not.
  const certificateName = encryptionOf(form).hostNameInCertificate;
  if (certificateName !== null && !isHostName(certificateName)) {
    errors.hostNameInCertificate = HOST_NAME_IN_CERTIFICATE_PROBLEM;
  }

  if (saving) {
    // A saved entry has its own name: there is no default to fall back on, so it can't be saved without one.
    if (selectedId !== null && !form.name.trim()) {
      errors.name = 'Name is required.';
    }
    const name = effectiveName(form);
    if (!errors.name && name.length > SAVED_CONNECTION_NAME_MAX_LENGTH) {
      errors.name = `Name must be at most ${SAVED_CONNECTION_NAME_MAX_LENGTH} characters.`;
    } else if (!errors.name && saved.some(s => s.id !== selectedId && s.name.trim().toUpperCase() === name.toUpperCase())) {
      errors.name = `A saved connection named "${name}" already exists.`;
    }
    if (selectedId === null && saved.length >= SAVED_CONNECTIONS_MAX) {
      errors.save = `You can save up to ${SAVED_CONNECTIONS_MAX} connections. Delete one first.`;
    }
  }
  return errors;
}

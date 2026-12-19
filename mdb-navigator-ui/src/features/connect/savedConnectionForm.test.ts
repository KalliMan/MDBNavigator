import { describe, expect, it } from 'vitest'
import { ConnectedResult } from '../../models/connect/connectedResult'
import { DATABASE_FEATURES } from '../../models/connect/databaseFeature'
import { SavedConnection } from '../../models/connect/savedConnection'
import { ServerType } from '../../types/serverTypeOptions'
import {
  ConnectForm, encryptionOf, formErrors, formFromConnected, formFromSaved, newConnectForm, rememberedPasswordId, sameTarget,
  serverTypeChanges, takesCertificateName, toConnectionSettings, toSavedInput,
} from './savedConnectionForm'

function form(changes: Partial<ConnectForm>): ConnectForm {
  return {
    name: '',
    serverType: ServerType.PostgreSQL,
    serverName: 'localhost',
    port: 5432,
    databaseName: '',
    userName: 'sa',
    password: '',
    color: null,
    rememberPassword: false,
    encryption: 'prefer',
    trustServerCertificate: true,
    hostNameInCertificate: '',
    ...changes,
  }
}

const sqlServerForm = (changes: Partial<ConnectForm> = {}) =>
  form({ serverType: ServerType.MSSQLServer, port: 1433, encryption: 'mandatory', ...changes })

function saved(changes: Partial<SavedConnection> = {}): SavedConnection {
  return {
    id: 's1', name: 'Saved', serverType: ServerType.PostgreSQL, serverName: 'localhost', port: 5432, databaseName: null,
    userName: 'sa', color: null, hasPassword: true, encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: null,
    ...changes,
  }
}

function connected(changes: Partial<ConnectedResult> = {}): ConnectedResult {
  return {
    connectionId: 'c1', connectionName: 'c1', serverType: ServerType.PostgreSQL, serverName: 'localhost', port: 5432, userName: 'sa',
    encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: null, features: [...DATABASE_FEATURES],
    savedConnectionId: 's1',
    ...changes,
  }
}

const defaults = { encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '' }
const sqlServerDefaults = { encryption: 'mandatory', trustServerCertificate: true, hostNameInCertificate: '' }

describe('serverTypeChanges', () => {
  it('moves the port to 1433 when it still holds 5432', () => {
    expect(serverTypeChanges(form({ port: 5432 }), ServerType.MSSQLServer)).toEqual({ serverType: ServerType.MSSQLServer, port: 1433, ...sqlServerDefaults })
  })

  it('fills an empty port with the new default', () => {
    expect(serverTypeChanges(form({ port: 0 }), ServerType.MSSQLServer)).toEqual({ serverType: ServerType.MSSQLServer, port: 1433, ...sqlServerDefaults })
  })

  it('moves an untouched 1433 back to 5432', () => {
    const changes = serverTypeChanges(form({ serverType: ServerType.MSSQLServer, port: 1433 }), ServerType.PostgreSQL)

    expect(changes).toEqual({ serverType: ServerType.PostgreSQL, port: 5432, ...defaults })
  })

  it('keeps a port the user typed', () => {
    expect(serverTypeChanges(form({ port: 14335 }), ServerType.MSSQLServer)).toEqual({ serverType: ServerType.MSSQLServer, ...sqlServerDefaults })
  })

  it('gives the new type its default encryption, whatever the old type had chosen', () => {
    const changes = serverTypeChanges(form({ encryption: 'verify-full', hostNameInCertificate: 'old.example.com' }), ServerType.MSSQLServer)

    expect(changes).toMatchObject(sqlServerDefaults)
  })
})

describe('sameTarget', () => {
  it("compares a target without a port with its server type's default port", () => {
    const target = { serverType: ServerType.MSSQLServer, serverName: 'localhost', userName: 'sa' }

    expect(sameTarget(form({ serverType: ServerType.MSSQLServer, port: 1433 }), target)).toBe(true)
    expect(sameTarget(form({ serverType: ServerType.MSSQLServer, port: 5432 }), target)).toBe(false)
  })
})

describe('encryption in the form', () => {
  it('starts with the dialect default, trusting and without a name', () => {
    expect(newConnectForm()).toMatchObject(defaults)
  })

  it('comes from a saved entry, a null name as empty', () => {
    expect(formFromSaved(saved({ encryption: 'verify-full', trustServerCertificate: false }))).toMatchObject(
      { encryption: 'verify-full', trustServerCertificate: false, hostNameInCertificate: '' })
    expect(formFromSaved(saved({ serverType: ServerType.MSSQLServer, encryption: 'strict', trustServerCertificate: false, hostNameInCertificate: 'db.example.com' })))
      .toMatchObject({ encryption: 'strict', trustServerCertificate: false, hostNameInCertificate: 'db.example.com' })
  })

  it('comes from the open connection', () => {
    expect(formFromConnected(connected({ encryption: 'require' }))).toMatchObject({ encryption: 'require', trustServerCertificate: true, hostNameInCertificate: '' })
  })
})

describe('encryptionOf', () => {
  it.each([
    ['prefer ignores the box and the name', form({ encryption: 'prefer', trustServerCertificate: false, hostNameInCertificate: 'x.example.com' }), { encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: null }],
    ['require ignores the box and the name', form({ encryption: 'require', trustServerCertificate: false, hostNameInCertificate: 'x.example.com' }), { encryption: 'require', trustServerCertificate: true, hostNameInCertificate: null }],
    ['verify-full checks and ignores the name', form({ encryption: 'verify-full', trustServerCertificate: true, hostNameInCertificate: 'x.example.com' }), { encryption: 'verify-full', trustServerCertificate: false, hostNameInCertificate: null }],
    ['mandatory trusting has no name', sqlServerForm({ trustServerCertificate: true, hostNameInCertificate: 'x.example.com' }), { encryption: 'mandatory', trustServerCertificate: true, hostNameInCertificate: null }],
    ['mandatory checking sends the trimmed name', sqlServerForm({ trustServerCertificate: false, hostNameInCertificate: ' x.example.com ' }), { encryption: 'mandatory', trustServerCertificate: false, hostNameInCertificate: 'x.example.com' }],
    ['mandatory checking with a blank name sends none', sqlServerForm({ trustServerCertificate: false, hostNameInCertificate: '  ' }), { encryption: 'mandatory', trustServerCertificate: false, hostNameInCertificate: null }],
    ['strict always checks, whatever the box says', sqlServerForm({ encryption: 'strict', trustServerCertificate: true, hostNameInCertificate: 'x.example.com' }), { encryption: 'strict', trustServerCertificate: false, hostNameInCertificate: 'x.example.com' }],
  ])('%s', (_name, f, expected) => {
    expect(encryptionOf(f)).toEqual(expected)
  })

  it('is what connect and save send', () => {
    const f = sqlServerForm({ encryption: 'strict', hostNameInCertificate: ' x.example.com' })
    const expected = { encryption: 'strict', trustServerCertificate: false, hostNameInCertificate: 'x.example.com' }

    expect(toConnectionSettings(f, null)).toMatchObject(expected)
    expect(toSavedInput(f, false)).toMatchObject(expected)
  })
})

describe('takesCertificateName', () => {
  it('is true for strict and for mandatory without trust only', () => {
    expect(takesCertificateName(sqlServerForm({ encryption: 'strict' }))).toBe(true)
    expect(takesCertificateName(sqlServerForm({ trustServerCertificate: false }))).toBe(true)
    expect(takesCertificateName(sqlServerForm({ trustServerCertificate: true }))).toBe(false)
    expect(takesCertificateName(form({ encryption: 'verify-full' }))).toBe(false)
  })
})

describe('rememberedPasswordId', () => {
  it('is the entry for the same choice', () => {
    expect(rememberedPasswordId(form({}), saved(), null)).toBe('s1')
  })

  it('is the entry for a stronger choice', () => {
    expect(rememberedPasswordId(form({ encryption: 'verify-full' }), saved(), null)).toBe('s1')
  })

  it('is null for a weaker choice, so the password must be typed', () => {
    const entry = saved({ encryption: 'verify-full', trustServerCertificate: false })

    expect(rememberedPasswordId(form({ encryption: 'require' }), entry, null)).toBeNull()
  })

  it('is null for SQL Server when the check is switched off', () => {
    const entry = saved({ serverType: ServerType.MSSQLServer, port: 1433, encryption: 'mandatory', trustServerCertificate: false })

    expect(rememberedPasswordId(sqlServerForm({ trustServerCertificate: true }), entry, null)).toBeNull()
    expect(rememberedPasswordId(sqlServerForm({ trustServerCertificate: false }), entry, null)).toBe('s1')
  })

  it('is null for another certificate name', () => {
    const entry = saved({ serverType: ServerType.MSSQLServer, port: 1433, encryption: 'strict', trustServerCertificate: false, hostNameInCertificate: 'a.example.com' })

    expect(rememberedPasswordId(sqlServerForm({ encryption: 'strict', hostNameInCertificate: 'b.example.com' }), entry, null)).toBeNull()
    expect(rememberedPasswordId(sqlServerForm({ encryption: 'strict', hostNameInCertificate: 'A.example.com' }), entry, null)).toBe('s1')
  })

  it('applies to a reconnect too', () => {
    const open = connected({ encryption: 'verify-full', trustServerCertificate: false })

    expect(rememberedPasswordId(form({ encryption: 'verify-full' }), null, open)).toBe('s1')
    expect(rememberedPasswordId(form({ encryption: 'prefer' }), null, open)).toBeNull()
  })
})

describe('formErrors: the certificate name', () => {
  const check = (f: ConnectForm) => formErrors(f, [], null, false, true).hostNameInCertificate

  it('refuses a name with other characters, with the same words as the server', () => {
    expect(check(sqlServerForm({ encryption: 'strict', hostNameInCertificate: 'db example.com' })))
      .toBe("The certificate name may contain only letters, digits, '.', '-' and '_' (at most 253 characters).")
  })

  it('refuses a name longer than 253 characters', () => {
    expect(check(sqlServerForm({ encryption: 'strict', hostNameInCertificate: 'a'.repeat(254) }))).toBeDefined()
  })

  it('accepts an empty name and a good one, spaces around it trimmed', () => {
    expect(check(sqlServerForm({ encryption: 'strict', hostNameInCertificate: '' }))).toBeUndefined()
    expect(check(sqlServerForm({ encryption: 'strict', hostNameInCertificate: ' db.example.com ' }))).toBeUndefined()
  })

  it('does not check a name the dialog does not show', () => {
    expect(check(sqlServerForm({ trustServerCertificate: true, hostNameInCertificate: 'not a name' }))).toBeUndefined()
    expect(check(form({ hostNameInCertificate: 'not a name' }))).toBeUndefined()
  })
})

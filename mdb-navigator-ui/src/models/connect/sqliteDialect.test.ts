import { describe, expect, it } from 'vitest'
import {
  formErrors, serverTypeChanges, silentReconnectSettings, toConnectionSettings, toDisplay, type ConnectForm,
} from '../../features/connect/savedConnectionForm'
import { offeredServerTypes, ServerType, serverTypeText } from '../../types/serverTypeOptions'
import { ConnectedResult } from './connectedResult'
import { hasAnalyze, hasRoutines, newObjectSchema, sqlDialect, usesNetwork } from './sqlDialect'

function form(changes: Partial<ConnectForm>): ConnectForm {
  return {
    name: '', serverType: ServerType.PostgreSQL, serverName: 'localhost', port: 5432, databaseName: '', userName: 'root', password: '',
    color: null, rememberPassword: false, encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '',
    ...changes,
  }
}

const SQLITE_SETTINGS = {
  serverType: ServerType.SQLite, serverName: '', port: 0, userName: '', password: '', databaseName: null, savedConnectionId: null,
}

function connected(changes: Partial<ConnectedResult>): ConnectedResult {
  return {
    connectionId: '1', connectionName: 'c', serverType: ServerType.PostgreSQL, serverName: 'db', port: 5432, userName: 'u', databaseName: null,
    encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: null, features: [],
    ...changes,
  }
}

describe('the SQLite dialect', () => {
  it('has its own values', () => {
    expect(sqlDialect(ServerType.SQLite)).toEqual({
      usesNetwork: false, defaultPort: 0, encryption: { label: '', defaultMode: 'prefer', options: [] }, hasSchemas: false, hasRoutines: false,
      tableNameMaxLength: 128, numbersAreDoubles: true, primaryKeyOnlyAtStart: true, copyKeepsChecks: true,
      importColumnTypes: [
        { value: 'Text', text: 'text' }, { value: 'Integer', text: 'integer' }, { value: 'Numeric', text: 'real' },
        { value: 'Boolean', text: 'boolean (1 or 0)' },
      ],
      hasAnalyze: false, defaultSchema: 'main', editorLanguage: 'sqlite',
    })
  })

  it('is the only one without a network, routines and Explain Analyze', () => {
    expect(usesNetwork(sqlDialect(ServerType.SQLite))).toBe(false)
    expect(hasRoutines(sqlDialect(ServerType.SQLite))).toBe(false)
    expect(hasAnalyze(sqlDialect(ServerType.SQLite))).toBe(false)
    for (const type of [ServerType.PostgreSQL, ServerType.MSSQLServer, ServerType.MySQL]) {
      expect(usesNetwork(sqlDialect(type))).toBe(true)
      expect(hasRoutines(sqlDialect(type))).toBe(true)
      expect(hasAnalyze(sqlDialect(type))).toBe(true)
      expect('usesNetwork' in sqlDialect(type)).toBe(false)
      expect('hasRoutines' in sqlDialect(type)).toBe(false)
      expect('hasAnalyze' in sqlDialect(type)).toBe(false)
    }
  })

  it("puts a new object into main, and not into the file's name", () => {
    expect(newObjectSchema(sqlDialect(ServerType.SQLite), 'sakila.db')).toBe('main')
  })

  it('is offered only where the server has a folder, or where it is shown already', () => {
    const offered = (sqlite: boolean, current: ServerType) => offeredServerTypes(sqlite, current).some(o => o.value === ServerType.SQLite)

    expect(offered(false, ServerType.PostgreSQL)).toBe(false)
    expect(offered(true, ServerType.PostgreSQL)).toBe(true)
    expect(offered(false, ServerType.SQLite)).toBe(true)
    expect(serverTypeText(ServerType.SQLite)).toBe('SQLite')
  })
})

describe('the connect form for SQLite', () => {
  it('moves an untouched port away and back, and keeps one the user typed', () => {
    expect(serverTypeChanges(form({ port: 5432 }), ServerType.SQLite).port).toBe(0)
    expect(serverTypeChanges(form({ serverType: ServerType.SQLite, port: 0 }), ServerType.PostgreSQL).port).toBe(5432)
    expect(serverTypeChanges(form({ port: 6000 }), ServerType.SQLite).port).toBeUndefined()
    expect(serverTypeChanges(form({ serverType: ServerType.SQLite, port: 6000 }), ServerType.PostgreSQL).port).toBeUndefined()
  })

  it('sends nothing but the server type', () => {
    const filled = form({ serverType: ServerType.SQLite, password: 'secret', databaseName: 'pagila', port: 6000 })

    expect(toConnectionSettings(filled, 'saved-1')).toEqual(SQLITE_SETTINGS)
  })

  it('has its own name and no color', () => {
    expect(toDisplay(form({ serverType: ServerType.SQLite, name: 'Mine', color: '#16a34a' }))).toEqual({ name: 'SQLite', color: null })
  })

  it('has nothing to be wrong', () => {
    const empty = form({ serverType: ServerType.SQLite, serverName: '', port: 0, userName: '' })

    expect(formErrors(empty, [], null, false, false)).toEqual({})
    expect(formErrors(empty, [], null, true, false)).toEqual({})
  })

  it('reconnects without asking: always for SQLite, otherwise only with a remembered password', () => {
    const sqlite = connected({ serverType: ServerType.SQLite, serverName: '', port: 0, userName: '' })

    expect(silentReconnectSettings(sqlite)).toEqual(SQLITE_SETTINGS)
    expect(silentReconnectSettings(connected({ savedConnectionId: 'saved-1' }))).toMatchObject({
      serverName: 'db', userName: 'u', password: '', savedConnectionId: 'saved-1',
    })
    expect(silentReconnectSettings(connected({}))).toBeNull()
  })
})

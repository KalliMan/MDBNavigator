import { describe, expect, it } from 'vitest'
import {
  formErrors, isWithoutSignIn, serverTypeChanges, silentReconnectSettings, toConnectionSettings, toSavedInput, type ConnectForm,
} from '../../features/connect/savedConnectionForm'
import { offeredServerTypes, ServerType, serverTypeText } from '../../types/serverTypeOptions'
import { ConnectedResult } from './connectedResult'
import { changesDocuments, hasAnalyze, hasRoutines, hasSchemas, isSignInOptional, lineComment, objectNames, sqlDialect, usesNetwork, writesSql } from './sqlDialect'

function form(changes: Partial<ConnectForm>): ConnectForm {
  return {
    name: '', serverType: ServerType.MongoDB, serverName: 'mongo', port: 27017, databaseName: '', userName: '', password: '',
    color: null, rememberPassword: false, encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '',
    ...changes,
  }
}

function connected(changes: Partial<ConnectedResult>): ConnectedResult {
  return {
    connectionId: '1', connectionName: 'c', serverType: ServerType.MongoDB, serverName: 'mongo', port: 27017, userName: '', databaseName: null,
    encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: null, features: [],
    ...changes,
  }
}

const OTHERS = [ServerType.PostgreSQL, ServerType.MSSQLServer, ServerType.MySQL, ServerType.SQLite]

describe('the MongoDB dialect', () => {
  it('has its own values', () => {
    expect(sqlDialect(ServerType.MongoDB)).toEqual({
      defaultPort: 27017, signInOptional: true, databaseHint: "Optional: the user's database (admin)",
      objectNames: { table: 'collection', tables: 'Collections', columns: 'Fields' }, changesDocuments: true, notSql: true,
      hasSchemas: false, hasRoutines: false, hasAnalyze: false, defaultSchema: '', editorLanguage: 'mongodb', lineComment: '//', newQueryText: 'db.{collection}.find({})',
      encryption: expect.any(Object) as unknown,
    })
    const dialect = sqlDialect(ServerType.MongoDB)
    expect([usesNetwork(dialect), hasSchemas(dialect), hasRoutines(dialect), hasAnalyze(dialect)]).toEqual([true, false, false, false])
  })

  it("has PostgreSQL's three SSL modes, prefer by default", () => {
    const { label, defaultMode, options } = sqlDialect(ServerType.MongoDB).encryption

    expect(label).toBe('SSL mode')
    expect(defaultMode).toBe('prefer')
    expect(options.map(o => `${o.value} ${o.text}`)).toEqual(['prefer prefer', 'require require', 'verify-full verify-full'])
    expect(options.every(o => o.hint)).toBe(true)
  })

  it('is the only one with its own words and without a needed user', () => {
    expect(isSignInOptional(sqlDialect(ServerType.MongoDB))).toBe(true)
    expect(objectNames(sqlDialect(ServerType.MongoDB)).tables).toBe('Collections')
    expect(changesDocuments(sqlDialect(ServerType.MongoDB))).toBe(true)
    expect(lineComment(sqlDialect(ServerType.MongoDB))).toBe('//')
    expect(writesSql(sqlDialect(ServerType.MongoDB))).toBe(false)
    for (const type of OTHERS) {
      expect(isSignInOptional(sqlDialect(type))).toBe(false)
      expect(objectNames(sqlDialect(type))).toEqual({ table: 'table', tables: 'Tables', columns: 'Columns' })
      expect(changesDocuments(sqlDialect(type))).toBe(false)
      expect(lineComment(sqlDialect(type))).toBe('--')
      expect(writesSql(sqlDialect(type))).toBe(true)
      expect('notSql' in sqlDialect(type)).toBe(false)
      expect('lineComment' in sqlDialect(type)).toBe(false)
      expect('changesDocuments' in sqlDialect(type)).toBe(false)
      expect('signInOptional' in sqlDialect(type)).toBe(false)
      expect('objectNames' in sqlDialect(type)).toBe(false)
      expect('databaseHint' in sqlDialect(type)).toBe(false)
    }
  })

  it('is offered always, also without a folder for SQLite', () => {
    expect(offeredServerTypes(false, ServerType.PostgreSQL).map(o => o.value)).toContain(ServerType.MongoDB)
    expect(serverTypeText(ServerType.MongoDB)).toBe('MongoDB')
  })
})

describe('the connect form for MongoDB', () => {
  it("moves PostgreSQL's untouched port to 27017", () => {
    expect(serverTypeChanges(form({ serverType: ServerType.PostgreSQL, port: 5432 }), ServerType.MongoDB)).toEqual({
      serverType: ServerType.MongoDB, port: 27017, encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '',
    })
  })

  it('needs neither a user nor a password', () => {
    expect(formErrors(form({}), [], null, false, false)).toEqual({})
    expect(formErrors(form({ userName: '  ' }), [], null, true, false)).toEqual({})
    expect(isWithoutSignIn(form({ userName: '  ' }))).toBe(true)
  })

  it('needs a password with a user, and a user with a password', () => {
    expect(formErrors(form({ userName: 'root' }), [], null, false, false)).toEqual({ password: 'Password is required.' })
    expect(formErrors(form({ password: 'secret' }), [], null, false, false)).toEqual({ userName: 'A password needs a user name.' })
    expect(formErrors(form({ userName: 'root', password: 'secret' }), [], null, false, false)).toEqual({})
  })

  it('still needs both for the other server types', () => {
    expect(formErrors(form({ serverType: ServerType.PostgreSQL }), [], null, false, false)).toEqual({
      userName: 'User is required.', password: 'Password is required.',
    })
  })

  it('sends no user for spaces, and remembers no password without one', () => {
    expect(toConnectionSettings(form({ userName: ' ' }), null)).toMatchObject({ userName: '', password: '', savedConnectionId: null })
    expect(toSavedInput(form({ userName: ' ', rememberPassword: true }), true)).toMatchObject({ userName: '', rememberPassword: false, password: null })
    expect(toSavedInput(form({ userName: 'root', password: 'secret' }), true)).toMatchObject({ userName: 'root', rememberPassword: true, password: 'secret' })
  })

  it('reconnects without asking when there is no user', () => {
    expect(silentReconnectSettings(connected({}))).toMatchObject({ serverType: ServerType.MongoDB, serverName: 'mongo', userName: '', password: '' })
    expect(silentReconnectSettings(connected({ userName: 'root' }))).toBeNull()
  })
})

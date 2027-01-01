import { describe, expect, it } from 'vitest'
import {
  formErrors, formFromConnected, serverTypeChanges, toConnectionSettings, type ConnectForm,
} from '../../features/connect/savedConnectionForm'
import { offeredServerTypes, ServerType, serverTypeText } from '../../types/serverTypeOptions'
import { ConnectedResult, openDatabaseOf } from './connectedResult'
import { convertsObjects, databaseIsService, emptyTextIsNull, hasAnalyze, hasPackages, hasRoutines, hasSchemas, hasSlowDefinitions, isSignInOptional, objectNames, sqlDialect, usesNetwork } from './sqlDialect'

function form(changes: Partial<ConnectForm>): ConnectForm {
  return {
    name: '', serverType: ServerType.Oracle, serverName: 'ora', port: 1521, databaseName: 'FREEPDB1', userName: 'scott', password: 'secret',
    color: null, rememberPassword: false, encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '',
    ...changes,
  }
}

function connected(changes: Partial<ConnectedResult>): ConnectedResult {
  return {
    connectionId: '1', connectionName: 'c', serverType: ServerType.Oracle, serverName: 'ora', port: 1521, userName: 'scott', databaseName: 'FREEPDB1',
    openDatabaseName: 'SCOTT', encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: null, features: [],
    ...changes,
  }
}

const OTHERS = [ServerType.PostgreSQL, ServerType.MSSQLServer, ServerType.MySQL, ServerType.SQLite, ServerType.MongoDB]

describe('the Oracle dialect', () => {
  it('has its own values', () => {
    expect(sqlDialect(ServerType.Oracle)).toEqual({
      defaultPort: 1521, databaseIsService: true, databaseHint: 'For example FREEPDB1', hasSchemas: false, hasPackages: true,
      convertsObjects: false, slowDefinitions: true, emptyTextIsNull: true, analyzeReadOnly: true, slowRollback: true, defaultSchema: '',
      tableNameMaxLength: 128, importColumnTypes: expect.any(Array) as unknown, editorLanguage: 'oracle', encryption: expect.any(Object) as unknown,
    })
    const dialect = sqlDialect(ServerType.Oracle)
    expect([usesNetwork(dialect), hasSchemas(dialect), hasRoutines(dialect), hasAnalyze(dialect), isSignInOptional(dialect)])
      .toEqual([true, false, true, true, false])
    expect(objectNames(dialect).tables).toBe('Tables')
  })

  it('names the types an import can give a new column, without a JSON one', () => {
    expect(sqlDialect(ServerType.Oracle).importColumnTypes?.map(type => `${type.value} ${type.text}`)).toEqual([
      'Text CLOB', 'Integer NUMBER(10)', 'BigInt NUMBER(19)', 'Numeric NUMBER', 'Boolean BOOLEAN or NUMBER(1)', 'Date DATE', 'Timestamp TIMESTAMP',
      'TimestampTz TIMESTAMP WITH TIME ZONE', 'Uuid VARCHAR2(36)',
    ])
  })

  it('has three modes, named by what they do, Preferred by default', () => {
    const { label, defaultMode, options } = sqlDialect(ServerType.Oracle).encryption

    expect(label).toBe('Encryption')
    expect(defaultMode).toBe('prefer')
    expect(options.map(o => `${o.value} ${o.text}`)).toEqual(['prefer Preferred', 'require Required', 'verify-full TLS, certificate checked'])
    expect(options.every(o => o.hint)).toBe(true)
  })

  it('is the only one whose database is a service', () => {
    expect(databaseIsService(sqlDialect(ServerType.Oracle))).toBe(true)
    for (const type of OTHERS) {
      expect(databaseIsService(sqlDialect(type))).toBe(false)
      expect('databaseIsService' in sqlDialect(type)).toBe(false)
    }
  })

  it('is the only one with packages, and the only one that Convert to… leaves out', () => {
    expect([hasPackages(sqlDialect(ServerType.Oracle)), convertsObjects(sqlDialect(ServerType.Oracle)), hasSlowDefinitions(sqlDialect(ServerType.Oracle))]).toEqual([true, false, true])
    for (const type of OTHERS) {
      expect([hasPackages(sqlDialect(type)), convertsObjects(sqlDialect(type)), hasSlowDefinitions(sqlDialect(type))]).toEqual([false, true, false])
    }
  })

  it('is the only one to which an empty text is NULL', () => {
    expect(emptyTextIsNull(sqlDialect(ServerType.Oracle))).toBe(true)
    expect(OTHERS.some(type => emptyTextIsNull(sqlDialect(type)))).toBe(false)
  })

  it('is offered only with its driver, and stays when shown already', () => {
    const values = (oracle: boolean, current = ServerType.PostgreSQL) => offeredServerTypes(false, current, oracle).map(o => o.value)

    expect(values(true)).toContain(ServerType.Oracle)
    expect(values(false)).not.toContain(ServerType.Oracle)
    expect(values(false, ServerType.Oracle)).toContain(ServerType.Oracle)
    expect(offeredServerTypes(false, ServerType.PostgreSQL).map(o => o.value)).not.toContain(ServerType.Oracle)
    expect(serverTypeText(ServerType.Oracle)).toBe('Oracle')
  })
})

describe('the connect form for Oracle', () => {
  it('sets the port and empties a database name, which is no service', () => {
    expect(serverTypeChanges(form({ serverType: ServerType.PostgreSQL, port: 5432, databaseName: 'pagila' }), ServerType.Oracle)).toEqual({
      serverType: ServerType.Oracle, port: 1521, databaseName: '', encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '',
    })
  })

  it('empties a service name for another type', () => {
    expect(serverTypeChanges(form({}), ServerType.PostgreSQL)).toMatchObject({ databaseName: '' })
  })

  it('keeps the database name between the others', () => {
    expect('databaseName' in serverTypeChanges(form({ serverType: ServerType.PostgreSQL, port: 5432 }), ServerType.MySQL)).toBe(false)
  })

  it('needs a service name of the characters one can have', () => {
    expect(formErrors(form({}), [], null, false, false)).toEqual({})
    expect(formErrors(form({ databaseName: ' sales.example.test ' }), [], null, false, false)).toEqual({})
    expect(formErrors(form({ databaseName: '  ' }), [], null, false, false)).toEqual({ databaseName: 'Service name is required.' })
    for (const name of ['x)(ADDRESS=', 'a b', 'Größe']) {
      expect(formErrors(form({ databaseName: name }), [], null, false, false)).toEqual({
        databaseName: "The service name may contain only letters, digits, '.', '_', '-', '$' and '#'.",
      })
    }
  })

  it('sends the service name as the database', () => {
    expect(toConnectionSettings(form({}), null)).toMatchObject({ serverType: ServerType.Oracle, databaseName: 'FREEPDB1' })
  })

  it('reconnects with the service, not with the schema that was opened', () => {
    expect(formFromConnected(connected({})).databaseName).toBe('FREEPDB1')
  })
})

describe('the database that a connection opens first', () => {
  it("is Oracle's schema, and elsewhere the database itself", () => {
    expect(openDatabaseOf(connected({}))).toBe('SCOTT')
    expect(openDatabaseOf(connected({ serverType: ServerType.PostgreSQL, databaseName: 'pagila', openDatabaseName: null }))).toBe('pagila')
    expect(openDatabaseOf(connected({ openDatabaseName: undefined, databaseName: null }))).toBeNull()
    expect(openDatabaseOf(null)).toBeNull()
    expect(openDatabaseOf(undefined)).toBeNull()
  })
})

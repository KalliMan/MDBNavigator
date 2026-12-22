import { describe, expect, it } from 'vitest'
import { serverTypeChanges, type ConnectForm } from '../../features/connect/savedConnectionForm'
import { ServerType } from '../../types/serverTypeOptions'
import { IMPORT_COLUMN_TYPES } from '../csvImport/csvImport'
import { hasSchemas, newObjectSchema, sqlDialect } from './sqlDialect'

function form(changes: Partial<ConnectForm>): ConnectForm {
  return {
    name: '', serverType: ServerType.PostgreSQL, serverName: 'localhost', port: 5432, databaseName: '', userName: 'root', password: '',
    color: null, rememberPassword: false, encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '',
    ...changes,
  }
}

describe('the MySQL and MariaDB dialect', () => {
  it('has its own values', () => {
    expect(sqlDialect(ServerType.MySQL)).toEqual({
      defaultPort: 3306, hasSchemas: false, analyzeReadOnly: true, slowRollback: true, tablesWithoutTransactions: true, lockedTablesInLocks: false, defaultSchema: '',
      editorLanguage: 'mysql', tableNameMaxLength: 64, importColumnTypes: expect.any(Array) as unknown,
      encryption: expect.any(Object) as unknown,
    })
  })

  it("names MySQL's SSL modes, PREFERRED first and by default, without VERIFY_CA", () => {
    const { label, defaultMode, options } = sqlDialect(ServerType.MySQL).encryption

    expect(label).toBe('SSL mode')
    expect(defaultMode).toBe('prefer')
    expect(options.map(o => `${o.value} ${o.text}`)).toEqual(['prefer PREFERRED', 'require REQUIRED', 'verify-full VERIFY_IDENTITY'])
    expect(options.every(o => o.hint)).toBe(true)
  })

  it('names the types an import can give a new column, one for each that the server knows', () => {
    const types = sqlDialect(ServerType.MySQL).importColumnTypes ?? []
    expect(types.map(t => t.value)).toEqual(IMPORT_COLUMN_TYPES.map(t => t.value))
    expect(types.map(t => t.text)).toEqual(['longtext', 'int', 'bigint', 'decimal', 'boolean', 'date', 'datetime', 'datetime (UTC)', 'char(36)', 'json'])
  })

  it('is the only one without schemas inside a database', () => {
    expect(hasSchemas(sqlDialect(ServerType.MySQL))).toBe(false)
    expect(hasSchemas(sqlDialect(ServerType.PostgreSQL))).toBe(true)
    expect(hasSchemas(sqlDialect(ServerType.MSSQLServer))).toBe(true)
  })

  it("puts a new object into the database, where the others have a default schema", () => {
    expect(newObjectSchema(sqlDialect(ServerType.MySQL), 'sakila')).toBe('sakila')
    expect(newObjectSchema(sqlDialect(ServerType.PostgreSQL), 'pagila')).toBe('public')
    expect(newObjectSchema(sqlDialect(ServerType.MSSQLServer), 'sakila')).toBe('dbo')
  })

  it("leaves PostgreSQL's and SQL Server's dialects without the fields", () => {
    expect('hasSchemas' in sqlDialect(ServerType.PostgreSQL)).toBe(false)
    expect('hasSchemas' in sqlDialect(ServerType.MSSQLServer)).toBe(false)
    expect('analyzeReadOnly' in sqlDialect(ServerType.PostgreSQL)).toBe(false)
    expect('analyzeReadOnly' in sqlDialect(ServerType.MSSQLServer)).toBe(false)
    expect('tablesWithoutTransactions' in sqlDialect(ServerType.PostgreSQL)).toBe(false)
    expect('tablesWithoutTransactions' in sqlDialect(ServerType.MSSQLServer)).toBe(false)
    expect('lockedTablesInLocks' in sqlDialect(ServerType.PostgreSQL)).toBe(false)
    expect('lockedTablesInLocks' in sqlDialect(ServerType.MSSQLServer)).toBe(false)
  })
})

describe('serverTypeChanges to and from MySQL', () => {
  it("moves PostgreSQL's untouched port to 3306 and starts with prefer", () => {
    expect(serverTypeChanges(form({ port: 5432 }), ServerType.MySQL)).toEqual({
      serverType: ServerType.MySQL, port: 3306, encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '',
    })
  })

  it("gives MySQL prefer when SQL Server's strict was chosen", () => {
    const changes = serverTypeChanges(
      form({ serverType: ServerType.MSSQLServer, port: 1433, encryption: 'strict', trustServerCertificate: false, hostNameInCertificate: 'sql.example.com' }),
      ServerType.MySQL,
    )

    expect(changes).toEqual({ serverType: ServerType.MySQL, port: 3306, encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '' })
  })

  it('keeps a port the user typed', () => {
    expect(serverTypeChanges(form({ port: 3307 }), ServerType.MySQL)).toEqual({
      serverType: ServerType.MySQL, encryption: 'prefer', trustServerCertificate: true, hostNameInCertificate: '',
    })
  })
})

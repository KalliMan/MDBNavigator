import { describe, expect, it } from 'vitest'
import { ServerType } from '../../types/serverTypeOptions'
import { sqlDialect } from './sqlDialect'

describe('sqlDialect', () => {
  it("has PostgreSQL's values", () => {
    expect(sqlDialect(ServerType.PostgreSQL)).toEqual({
      defaultPort: 5432, defaultSchema: 'public', editorLanguage: 'pgsql', serverDatabase: 'postgres', encryption: expect.any(Object) as unknown,
    })
  })

  it("has SQL Server's values", () => {
    expect(sqlDialect(ServerType.MSSQLServer)).toEqual({
      defaultPort: 1433, defaultSchema: 'dbo', editorLanguage: 'sql', serverDatabase: 'master', slowRollback: true, tableNameMaxLength: 128, importColumnTypes: expect.any(Array) as unknown,
      encryption: expect.any(Object) as unknown,
    })
  })

  it('names the import types of SQL Server, text first', () => {
    expect(sqlDialect(ServerType.MSSQLServer).importColumnTypes?.map(type => `${type.value} ${type.text}`)).toEqual([
      'Text nvarchar(max)', 'Integer int', 'BigInt bigint', 'Numeric decimal', 'Boolean bit', 'Date date', 'Timestamp datetime2',
      'TimestampTz datetimeoffset', 'Uuid uniqueidentifier',
    ])
  })

  it("names PostgreSQL's SSL modes as pgAdmin does, prefer first and by default", () => {
    const { label, defaultMode, options } = sqlDialect(ServerType.PostgreSQL).encryption

    expect(label).toBe('SSL mode')
    expect(defaultMode).toBe('prefer')
    expect(options.map(o => o.value)).toEqual(['prefer', 'require', 'verify-full'])
    expect(options.every(o => o.value === o.text && o.hint)).toBe(true)
  })

  it("names SQL Server's encryption as SSMS does, Mandatory by default", () => {
    const { label, defaultMode, options } = sqlDialect(ServerType.MSSQLServer).encryption

    expect(label).toBe('Encryption')
    expect(defaultMode).toBe('mandatory')
    expect(options.map(o => `${o.value} ${o.text}`)).toEqual(['mandatory Mandatory', 'strict Strict'])
  })

  it("gives PostgreSQL's dialect to a server type without its own", () => {
    const postgres = sqlDialect(ServerType.PostgreSQL)

    expect(sqlDialect(null)).toBe(postgres)
    expect(sqlDialect(undefined)).toBe(postgres)
    expect(sqlDialect(ServerType.None)).toBe(postgres)
  })
})

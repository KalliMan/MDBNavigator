import { describe, expect, it } from 'vitest'
import { ServerType } from '../../types/serverTypeOptions'
import { sqlDialect } from './sqlDialect'

describe('sqlDialect', () => {
  it("has PostgreSQL's values", () => {
    expect(sqlDialect(ServerType.PostgreSQL)).toEqual({ defaultPort: 5432, defaultSchema: 'public', editorLanguage: 'pgsql' })
  })

  it("has SQL Server's values", () => {
    expect(sqlDialect(ServerType.MSSQLServer)).toEqual({
      defaultPort: 1433, defaultSchema: 'dbo', editorLanguage: 'sql', slowRollback: true, tableNameMaxLength: 128,
    })
  })

  it("gives PostgreSQL's dialect to a server type without its own", () => {
    const postgres = sqlDialect(ServerType.PostgreSQL)

    expect(sqlDialect(null)).toBe(postgres)
    expect(sqlDialect(undefined)).toBe(postgres)
    expect(sqlDialect(ServerType.None)).toBe(postgres)
  })
})

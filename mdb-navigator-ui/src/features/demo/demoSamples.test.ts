import { describe, expect, it } from 'vitest'
import type { DemoSettings } from '../../models/auth/auth'
import { ServerType } from '../../types/serverTypeOptions'
import { demoServerNames, joinNames } from './demoSamples'

const demo = (...serverTypes: ServerType[]): DemoSettings => ({
  contactEmail: 'support@example.test',
  sessionMinutes: 10,
  connectionName: 'Sample',
  otherSamples: serverTypes.map(serverType => ({ serverType, name: serverType })),
  violationsBeforeBlock: 20,
  blockHours: 24,
  publicInviteCode: null,
})

describe('demoServerNames', () => {
  it('names only PostgreSQL without further samples, or before the settings are there', () => {
    expect(demoServerNames(demo())).toEqual(['PostgreSQL'])
    expect(demoServerNames(null)).toEqual(['PostgreSQL'])
    expect(demoServerNames(undefined)).toEqual(['PostgreSQL'])
  })

  it('names the further samples in their order', () => {
    expect(demoServerNames(demo(ServerType.MSSQLServer, ServerType.MySQL))).toEqual(['PostgreSQL', 'SQL Server', 'MySQL / MariaDB'])
    expect(demoServerNames(demo(ServerType.MySQL))).toEqual(['PostgreSQL', 'MySQL / MariaDB'])
  })
})

describe('joinNames', () => {
  it('joins one, two and three names', () => {
    expect(joinNames(['PostgreSQL'])).toBe('PostgreSQL')
    expect(joinNames(['PostgreSQL', 'SQL Server'])).toBe('PostgreSQL and SQL Server')
    expect(joinNames(['PostgreSQL', 'SQL Server', 'MySQL / MariaDB'])).toBe('PostgreSQL, SQL Server and MySQL / MariaDB')
  })
})

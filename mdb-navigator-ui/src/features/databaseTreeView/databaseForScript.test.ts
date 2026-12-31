import { describe, expect, it } from 'vitest'
import { databaseForScript } from './databaseForScript'

describe('databaseForScript', () => {
  const databases = ['app', 'master', 'other']

  it("takes the connection's own database", () => {
    expect(databaseForScript('other', databases, 'app', 'master')).toBe('app')
    expect(databaseForScript(null, databases, 'app', 'master')).toBe('app')
  })

  it("takes the server's own when the target is the connection's database", () => {
    expect(databaseForScript('app', databases, 'app', 'master')).toBe('master')
  })

  it('takes any other one where neither is there', () => {
    expect(databaseForScript('app', ['app', 'other'], 'app', 'master')).toBe('other')
    expect(databaseForScript('app', ['app', 'other'], null, undefined)).toBe('other')
    // Not a default that the list doesn't have.
    expect(databaseForScript(null, ['app'], 'gone', undefined)).toBe('app')
  })

  it('is the target itself when there is only that one', () => {
    expect(databaseForScript('app', ['app'], 'app', 'master')).toBe('app')
    expect(databaseForScript(null, [], undefined, undefined)).toBe('')
  })
})

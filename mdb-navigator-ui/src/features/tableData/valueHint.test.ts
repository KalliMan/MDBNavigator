import { describe, expect, it } from 'vitest'
import { ServerType } from '../../types/serverTypeOptions'
import { valueHint } from './valueHint'

describe('valueHint', () => {
  it('explains the values of SQLite only', () => {
    expect(valueHint(ServerType.SQLite)).toContain("x'00FF' is a blob")
    expect(valueHint(ServerType.PostgreSQL)).toBeNull()
    expect(valueHint(null)).toBeNull()
  })
})

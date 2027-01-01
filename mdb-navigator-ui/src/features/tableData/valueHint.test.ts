import { describe, expect, it } from 'vitest'
import { ServerType } from '../../types/serverTypeOptions'
import { valueHint } from './valueHint'

describe('valueHint', () => {
  it('explains the values of SQLite, and the empty text of Oracle', () => {
    expect(valueHint(ServerType.SQLite)).toContain("x'00FF' is a blob")
    expect(valueHint(ServerType.Oracle)).toBe('To Oracle an empty text is NULL, so one that is typed is saved as NULL.')
    expect(valueHint(ServerType.PostgreSQL)).toBeNull()
    expect(valueHint(null)).toBeNull()
  })
})

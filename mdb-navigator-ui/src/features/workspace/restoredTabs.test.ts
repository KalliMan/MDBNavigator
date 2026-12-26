import { describe, expect, it } from 'vitest'
import { lostTextsWarning, restoredTabs } from './restoredTabs'
import { StoredWorkspace } from './storedWorkspace'

function workspace(texts: (string | null)[]): StoredWorkspace {
  return {
    version: 1,
    connections: [],
    views: [],
    order: [],
    pinned: [],
    activeId: null,
    tabCounter: texts.length,
    queryTabs: texts.map((text, i) => ({
      id: `t${i}`, title: `Query ${i + 1}`, name: '', openedAt: i, text, edited: i === 0,
      target: { connectionId: 'c1', serverName: 'S', databaseName: 'db', address: '', color: '#16a34a' },
    })),
  }
}

describe('restoredTabs', () => {
  it('is empty without a stored workspace', () => {
    expect(restoredTabs(null)).toEqual([])
  })

  it('brings the text and the target back and runs nothing', () => {
    const [first, second] = restoredTabs(workspace(['select 1', null]))
    expect(first.startText).toBe('select 1')
    expect(first.restoredEdited).toBe(true)
    expect(first.databaseCommandQuery).toMatchObject({
      connectionId: 'c1', databaseName: 'db', cmdQuery: 'select 1', executeImmediately: false,
    })
    expect(second.startText).toBe('')
    expect(second.restoredEdited).toBe(false)
    expect(first.databaseCommandQuery.id).not.toBe(second.databaseCommandQuery.id)
  })
})

describe('lostTextsWarning', () => {
  it('says nothing when every text came back', () => {
    expect(lostTextsWarning(null)).toBeNull()
    expect(lostTextsWarning(workspace(['a', '']))).toBeNull()
  })

  it('names one tab', () => {
    expect(lostTextsWarning(workspace([null]))).toBe('The text of "Query 1" was too long to keep over a reload.')
  })

  it('counts several and names at most five', () => {
    expect(lostTextsWarning(workspace([null, null])))
      .toBe('The texts of 2 tabs were too long to keep over a reload: Query 1, Query 2.')
    expect(lostTextsWarning(workspace(Array.from({ length: 6 }, () => null))))
      .toBe('The texts of 6 tabs were too long to keep over a reload: Query 1, Query 2, Query 3, Query 4, Query 5, ….')
  })
})

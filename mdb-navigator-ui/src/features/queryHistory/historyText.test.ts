import { describe, expect, it } from 'vitest'
import { HistoryEntry } from './historyEntry'
import { historyDetail } from './historyText'
import { addEntry, HistoryStorage, loadHistory, saveHistory } from './historyStore'

const entry = (changes: Partial<HistoryEntry>): HistoryEntry => ({
  id: '1', text: 'db.films.find()', ranAtUtc: '2026-12-26T12:00:00Z', serverName: 'mongo', address: 'root@mongo:27017', databaseName: 'shop',
  status: 'Completed', elapsedMs: 12, rowCount: 3, recordsAffected: -1, plan: false,
  ...changes,
})

// Without the date, which is in the words of the PC's language.
const detail = (changes: Partial<HistoryEntry>) => historyDetail(entry(changes)).slice(1)

describe('historyDetail', () => {
  it('says where a run was, how long it took and what it returned', () => {
    expect(detail({})).toEqual(['mongo · shop', '12 ms', '3 rows'])
    expect(detail({ rowCount: 1, elapsedMs: 1500, plan: true })).toEqual(['mongo · shop', 'Explain', '1.5 s', '1 row'])
    expect(detail({ rowCount: 0, recordsAffected: 5 })).toEqual(['mongo · shop', '12 ms'])
    expect(detail({ rowCount: null, recordsAffected: null, elapsedMs: null })).toEqual(['mongo · shop'])
  })

  it('says of documents also how many were changed', () => {
    expect(detail({ documents: true })).toEqual(['mongo · shop', '12 ms', '3 rows'])
    expect(detail({ documents: true, rowCount: 1, recordsAffected: 5000 })).toEqual(['mongo · shop', '12 ms', '1 row, 5,000 documents affected'])
    expect(detail({ documents: true, rowCount: 0, recordsAffected: 0 })).toEqual(['mongo · shop', '12 ms', '0 documents affected'])
    expect(detail({ documents: true, rowCount: null, recordsAffected: null })).toEqual(['mongo · shop', '12 ms'])
  })
})

describe("a MongoDB run in the browser's list", () => {
  it('comes back as it was, beside the older entries', () => {
    const kept = new Map<string, string>()
    const storage: HistoryStorage = { getItem: key => kept.get(key) ?? null, setItem: (key, value) => void kept.set(key, value), removeItem: key => void kept.delete(key) }
    const older = entry({ id: '0', text: 'select 1' })
    const command = entry({ text: "// all\ndb.films.updateMany({ title: 'Ä \\'x\\'' }, { $set: { a: /b\"c/i } })", documents: true, recordsAffected: 2, rowCount: 1 })

    saveHistory(storage, 'k', addEntry([older], command))

    expect(loadHistory(storage, 'k')).toEqual([command, older])
  })
})

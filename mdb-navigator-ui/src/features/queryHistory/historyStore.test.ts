import { describe, expect, it } from 'vitest'
import { HISTORY_MAX_BYTES, HISTORY_MAX_ENTRIES, HISTORY_MAX_TEXT_LENGTH, HistoryEntry } from './historyEntry'
import {
  addEntry, clearHistory, filterHistory, HISTORY_KEY_PREFIX, historyKey, HistoryStorage, historyServers, loadHistory,
  removeEntry, saveHistory
} from './historyStore'

let counter = 0

function entry(overrides: Partial<HistoryEntry> = {}): HistoryEntry {
  counter += 1
  return {
    id: `id-${counter}`,
    text: `select ${counter}`,
    ranAtUtc: '2026-12-12T10:00:00Z',
    serverName: 'Local',
    address: 'postgres@localhost:5432',
    databaseName: 'pagila',
    status: 'Completed',
    elapsedMs: 12,
    rowCount: 1,
    recordsAffected: 0,
    plan: false,
    ...overrides,
  }
}

// A storage in memory; `failSets` makes the next that many setItem calls throw, as a full browser storage does.
function fakeStorage(initial: Record<string, string> = {}, failSets = 0): HistoryStorage & { data: Record<string, string> } {
  const data = { ...initial }
  let failures = failSets
  return {
    data,
    getItem: key => (key in data ? data[key] : null),
    setItem: (key, value) => {
      if (failures > 0) {
        failures -= 1
        throw new Error('QuotaExceededError')
      }
      data[key] = value
    },
    removeItem: key => { delete data[key] },
  }
}

describe('historyKey', () => {
  it('puts the owner after the versioned prefix', () => {
    expect(historyKey('local')).toBe('mdbnav.history.v1:local')
    expect(historyKey('a@b.com')).toBe(`${HISTORY_KEY_PREFIX}a@b.com`)
  })
})

describe('addEntry', () => {
  it('puts the newest first', () => {
    const first = entry()
    const second = entry()
    expect(addEntry([first], second).map(e => e.id)).toEqual([second.id, first.id])
  })

  it('replaces the newest entry when the same text ran on the same server and database again', () => {
    const first = entry({ text: 'select 1' })
    const again = entry({ text: 'select 1', status: 'Failed' })
    const result = addEntry([first], again)
    expect(result).toHaveLength(1)
    expect(result[0].id).toBe(again.id)
    expect(result[0].status).toBe('Failed')
  })

  it('adds an entry for the same text on another database', () => {
    const first = entry({ text: 'select 1' })
    const other = entry({ text: 'select 1', databaseName: 'postgres' })
    expect(addEntry([first], other)).toHaveLength(2)
  })

  it('adds an entry for the same text on another server', () => {
    const first = entry({ text: 'select 1' })
    const other = entry({ text: 'select 1', address: 'other@host:5432' })
    expect(addEntry([first], other)).toHaveLength(2)
  })

  it('adds the same text again when another run came in between', () => {
    const first = entry({ text: 'select 1' })
    const between = entry({ text: 'select 2' })
    const again = entry({ text: 'select 1' })
    expect(addEntry([between, first], again)).toHaveLength(3)
  })

  it('skips a text over the limit', () => {
    const existing = [entry()]
    const result = addEntry(existing, entry({ text: 'x'.repeat(HISTORY_MAX_TEXT_LENGTH + 1) }))
    expect(result).toBe(existing)
  })

  it('keeps a text exactly at the limit', () => {
    expect(addEntry([], entry({ text: 'x'.repeat(HISTORY_MAX_TEXT_LENGTH) }))).toHaveLength(1)
  })

  it('cuts the list at the maximum, dropping the oldest', () => {
    let list: HistoryEntry[] = []
    for (let i = 0; i < HISTORY_MAX_ENTRIES + 5; i++) {
      list = addEntry(list, entry({ text: `select ${i}` }))
    }
    expect(list).toHaveLength(HISTORY_MAX_ENTRIES)
    expect(list[0].text).toBe(`select ${HISTORY_MAX_ENTRIES + 4}`)
    expect(list[list.length - 1].text).toBe('select 5')
  })
})

describe('removeEntry', () => {
  it('removes only the entry with that id', () => {
    const a = entry()
    const b = entry()
    expect(removeEntry([a, b], a.id)).toEqual([b])
  })
})

describe('loadHistory', () => {
  it('is empty when nothing is stored', () => {
    expect(loadHistory(fakeStorage(), 'k')).toEqual([])
  })

  it('reads what was saved', () => {
    const list = [entry(), entry()]
    const storage = fakeStorage({ k: JSON.stringify(list) })
    expect(loadHistory(storage, 'k')).toEqual(list)
  })

  it('is empty when the JSON is broken', () => {
    expect(loadHistory(fakeStorage({ k: '{not json' }), 'k')).toEqual([])
  })

  it('is empty when the JSON is not an array', () => {
    expect(loadHistory(fakeStorage({ k: '{"a":1}' }), 'k')).toEqual([])
  })

  it('leaves out items that are not entries', () => {
    const good = entry()
    const storage = fakeStorage({ k: JSON.stringify([good, 5, null, { text: 'no id' }]) })
    expect(loadHistory(storage, 'k')).toEqual([good])
  })

  it('is empty when the browser refuses to read', () => {
    const storage: HistoryStorage = {
      getItem: () => { throw new Error('denied') },
      setItem: () => undefined,
      removeItem: () => undefined,
    }
    expect(loadHistory(storage, 'k')).toEqual([])
  })
})

describe('saveHistory', () => {
  it('writes the list and returns it', () => {
    const storage = fakeStorage()
    const list = [entry(), entry()]
    expect(saveHistory(storage, 'k', list)).toEqual(list)
    expect(JSON.parse(storage.data.k)).toEqual(list)
  })

  it('drops the oldest entries until the JSON fits the byte limit', () => {
    const storage = fakeStorage()
    // Each text is 40,000 characters: well under the per-text limit, so 60 of them are about 2.4 MB.
    const list = Array.from({ length: 60 }, (_, i) => entry({ text: `${i}`.padEnd(40_000, 'x') }))
    const written = saveHistory(storage, 'k', list)
    expect(written.length).toBeLessThan(60)
    expect(written.length).toBeGreaterThan(0)
    expect(storage.data.k.length).toBeLessThanOrEqual(HISTORY_MAX_BYTES)
    // The newest entries are the ones kept.
    expect(written).toEqual(list.slice(0, written.length))
  })

  it('drops the older half and tries again when the browser refuses', () => {
    const storage = fakeStorage({}, 1)
    const list = [entry(), entry(), entry(), entry()]
    const written = saveHistory(storage, 'k', list)
    expect(written).toEqual(list.slice(0, 2))
    expect(JSON.parse(storage.data.k)).toEqual(list.slice(0, 2))
  })

  it('swallows a second refusal and writes nothing', () => {
    const storage = fakeStorage({}, 2)
    const written = saveHistory(storage, 'k', [entry(), entry()])
    expect(written).toEqual([])
    expect(storage.data.k).toBeUndefined()
  })

  it('removes the key for an empty list', () => {
    const storage = fakeStorage({ k: '[]' })
    expect(saveHistory(storage, 'k', [])).toEqual([])
    expect('k' in storage.data).toBe(false)
  })
})

describe('clearHistory', () => {
  it('removes the key', () => {
    const storage = fakeStorage({ k: '[]', other: 'x' })
    clearHistory(storage, 'k')
    expect(storage.data).toEqual({ other: 'x' })
  })

  it('does not throw when the browser refuses', () => {
    const storage: HistoryStorage = {
      getItem: () => null,
      setItem: () => undefined,
      removeItem: () => { throw new Error('denied') },
    }
    expect(() => clearHistory(storage, 'k')).not.toThrow()
  })
})

describe('filterHistory', () => {
  const orders = entry({ text: 'SELECT * FROM orders WHERE total > 10', serverName: 'Shop', address: 'a@shop:5432', databaseName: 'sales' })
  const users = entry({ text: 'select name from users', serverName: 'Shop', address: 'a@shop:5432', databaseName: 'auth' })
  const films = entry({ text: 'select title from film', serverName: 'Local', address: 'b@local:5432', databaseName: 'pagila' })
  const all = [orders, users, films]

  it('returns everything for an empty search and no server', () => {
    expect(filterHistory(all, '', null)).toEqual(all)
    expect(filterHistory(all, '   ', null)).toEqual(all)
  })

  it('ignores case', () => {
    expect(filterHistory(all, 'ORDERS', null)).toEqual([orders])
  })

  it('needs every word, in any order', () => {
    expect(filterHistory(all, 'total select', null)).toEqual([orders])
    expect(filterHistory(all, 'select nothing', null)).toEqual([])
  })

  it('also looks in the server and database names', () => {
    expect(filterHistory(all, 'pagila', null)).toEqual([films])
    expect(filterHistory(all, 'shop', null)).toEqual([orders, users])
    expect(filterHistory(all, 'shop auth', null)).toEqual([users])
  })

  it('narrows to one server by address', () => {
    expect(filterHistory(all, '', 'b@local:5432')).toEqual([films])
    expect(filterHistory(all, 'select', 'a@shop:5432')).toEqual([orders, users])
  })
})

describe('historyServers', () => {
  it('lists each server once, by first appearance', () => {
    const list = [
      entry({ address: 'a@x:1', serverName: 'X' }),
      entry({ address: 'b@y:1', serverName: 'Y' }),
      entry({ address: 'a@x:1', serverName: 'X renamed' }),
    ]
    expect(historyServers(list)).toEqual([
      { address: 'a@x:1', serverName: 'X' },
      { address: 'b@y:1', serverName: 'Y' },
    ])
  })

  it('is empty for an empty list', () => {
    expect(historyServers([])).toEqual([])
  })
})

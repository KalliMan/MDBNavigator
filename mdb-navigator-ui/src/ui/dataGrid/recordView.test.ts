import { afterEach, describe, expect, it, vi } from 'vitest'
import { handleRowKeys, matchingColumns, storedRecordView, storeRecordView } from './recordView'

const columns = ['film_id', 'title', 'rental_rate', 'Rental_Duration'].map(name => ({ name }))

// Node has no localStorage of the browser's kind; these stand in for it.
function stubStorage() {
  const values = new Map<string, string>()
  vi.stubGlobal('localStorage', {
    getItem: (key: string) => values.get(key) ?? null,
    setItem: (key: string, value: string) => void values.set(key, value),
  })
  return values
}

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('matchingColumns', () => {
  it('gives all columns for an empty text, or one of spaces only', () => {
    expect(matchingColumns(columns, '')).toEqual([0, 1, 2, 3])
    expect(matchingColumns(columns, '   ')).toEqual([0, 1, 2, 3])
  })

  it('finds a part of a name, whatever the case and the spaces around it', () => {
    expect(matchingColumns(columns, ' RENTAL ')).toEqual([2, 3])
    expect(matchingColumns(columns, 'itl')).toEqual([1])
  })

  it('gives nothing when no name contains the text', () => {
    expect(matchingColumns(columns, 'x')).toEqual([])
  })
})

describe('storedRecordView', () => {
  it('is the dialog until a form was stored', () => {
    stubStorage()
    expect(storedRecordView()).toBe('dialog')
  })

  it('gives back the stored form, under the agreed key', () => {
    const values = stubStorage()
    storeRecordView('panel')
    expect(storedRecordView()).toBe('panel')
    expect(values.get('mdbnavigator.recordView')).toBe('panel')
    storeRecordView('dialog')
    expect(storedRecordView()).toBe('dialog')
  })

  it('is the dialog for anything else in storage', () => {
    stubStorage().set('mdbnavigator.recordView', 'sideways')
    expect(storedRecordView()).toBe('dialog')
  })

  it('is the dialog, and storing does nothing, when storage is blocked', () => {
    vi.stubGlobal('localStorage', {
      getItem: () => {
        throw new Error('blocked')
      },
      setItem: () => {
        throw new Error('blocked')
      },
    })
    expect(() => storeRecordView('panel')).not.toThrow()
    expect(storedRecordView()).toBe('dialog')
  })
})

describe('handleRowKeys', () => {
  function press(key: string, altKey: boolean, defaultPrevented = false) {
    const onMove = vi.fn()
    const preventDefault = vi.fn()
    handleRowKeys({ key, altKey, defaultPrevented, preventDefault }, onMove)
    return { onMove, preventDefault }
  }

  it('moves with Alt and the up or down arrow', () => {
    expect(press('ArrowUp', true).onMove).toHaveBeenCalledWith(-1)
    const down = press('ArrowDown', true)
    expect(down.onMove).toHaveBeenCalledWith(1)
    expect(down.preventDefault).toHaveBeenCalled()
  })

  it('leaves other keys, arrows without Alt and keys already handled alone', () => {
    expect(press('ArrowUp', false).onMove).not.toHaveBeenCalled()
    expect(press('ArrowLeft', true).onMove).not.toHaveBeenCalled()
    expect(press('ArrowDown', true, true).onMove).not.toHaveBeenCalled()
  })
})

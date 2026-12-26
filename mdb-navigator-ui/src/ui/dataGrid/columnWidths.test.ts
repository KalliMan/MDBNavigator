import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest'
import type { DataGridColumn } from './DataGrid'
import { computeColumnWidths } from './columnWidths'

const column = (name: string): DataGridColumn => ({ name, typeName: 'string', category: 'Text' })

// Without a canvas every character counts 7.8 px.
beforeAll(() => {
  vi.stubGlobal('document', { createElement: () => ({ getContext: () => null }) })
})
afterAll(() => {
  vi.unstubAllGlobals()
})

describe('computeColumnWidths', () => {
  it('fits the header and the widest of the first rows', () => {
    const [short, long] = computeColumnWidths([column('a'), column('b')], [['x', 'x'.repeat(50)], ['x', 'x']])

    expect(short).toBe(60)
    expect(long).toBe(Math.ceil(50 * 7.8) + 20)
  })

  it('keeps the known widths and measures only the columns that came later', () => {
    const rows = [...Array.from({ length: 2000 }, () => ['x'.repeat(90)]), ['x', 'x'.repeat(50)]]

    expect(computeColumnWidths([column('a'), column('late')], rows, [123])).toEqual([123, Math.ceil(50 * 7.8) + 20])
  })

  it('finds the values of a late column also when everything arrives at once', () => {
    const rows = [...Array.from({ length: 2000 }, () => ['x']), ['x', 'x'.repeat(50)]]

    expect(computeColumnWidths([column('a'), column('late')], rows)).toEqual([60, Math.ceil(50 * 7.8) + 20])
  })

  it('takes the header alone when no row has the column', () => {
    expect(computeColumnWidths([column('a')], [[], []])).toEqual([60])
  })
})

import { describe, expect, it } from 'vitest'
import { gapAt, groupOf, movesTab } from './tabDrag'

// Four tabs, 100 px each.
const middles = [50, 150, 250, 350]

describe('gapAt', () => {
  it('changes at the middle of a tab', () => {
    const all = groupOf(false, 0, 4)
    expect(gapAt(middles, 149, all)).toBe(1)
    expect(gapAt(middles, 151, all)).toBe(2)
    expect(gapAt(middles, -500, all)).toBe(0)
    expect(gapAt(middles, 5000, all)).toBe(4)
  })
  it('keeps pinned tabs and the others apart', () => {
    expect(gapAt(middles, 5000, groupOf(true, 2, 4))).toBe(2)
    expect(gapAt(middles, 0, groupOf(false, 2, 4))).toBe(2)
  })
})

describe('movesTab', () => {
  it('is false for the gaps on both sides of the tab', () => {
    expect([0, 1, 2, 3].map(gap => movesTab(1, gap))).toEqual([true, false, false, true])
  })
})
